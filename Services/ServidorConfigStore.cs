using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BioChecadorAPI.DTOs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace BioChecadorAPI.Services
{
    public interface IServidorConfigStore
    {
        List<ServidorResumenDto> ListarResumen();
        ServidorResumenDto? ObtenerResumen(string id);
        ServidorResumenDto? ObtenerActivo();
        string ObtenerActivoId();
        string ObtenerPrincipalId();
        bool ExisteServidor(string id);
        string ConstruirConnectionString(string? serverId = null, int timeoutSegundos = 15);
        string ObtenerNominaDocApiUrl(string? serverId = null);
        Task<ProbarServidorResponseDto> ProbarConexionAsync(ProbarServidorRequestDto dto);
        Task<(bool Success, string Message, ServidorResumenDto? Servidor)> CrearAsync(CrearServidorRequestDto dto);
        Task<(bool Success, string Message, ServidorResumenDto? Servidor)> ActualizarAsync(string id, ActualizarServidorRequestDto dto);
        Task<(bool Success, string Message, ServidorResumenDto? Servidor)> ActivarAsync(string id);
        Task<(bool Success, string Message)> EliminarAsync(string id);
    }

    public class ServidorConfigStore : IServidorConfigStore
    {
        private sealed class ServidorAlmacenItem
        {
            public string Id { get; set; } = string.Empty;
            public string Nombre { get; set; } = string.Empty;
            public string Host { get; set; } = string.Empty;
            public string BaseDatos { get; set; } = string.Empty;
            public string Usuario { get; set; } = string.Empty;
            public string PasswordCifrado { get; set; } = string.Empty;
            public bool TrustServerCertificate { get; set; } = true;
            public bool Encrypt { get; set; } = false;
            public string? NominaDocApiUrl { get; set; }
            public bool EsPrincipal { get; set; }
            public DateTime FechaCreacionUtc { get; set; } = DateTime.UtcNow;
        }

        private sealed class CatalogoServidoresArchivo
        {
            public string? ServidorActivoId { get; set; }
            public List<ServidorAlmacenItem> Servidores { get; set; } = new();
        }

        private readonly IConfiguration _configuration;
        private readonly IDataProtector _protector;
        private readonly string _rutaArchivo;
        private readonly SemaphoreSlim _archivoLock = new(1, 1);
        private readonly object _memoriaLock = new();
        private CatalogoServidoresArchivo _catalogo = new();

        public ServidorConfigStore(IConfiguration configuration, IDataProtectionProvider dataProtectionProvider)
        {
            _configuration = configuration;
            _protector = dataProtectionProvider.CreateProtector("BioChecadorAPI.Servidores.Password.v1");

            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "BioChecadorAPI");
            Directory.CreateDirectory(appDataDir);

            _rutaArchivo = Path.Combine(appDataDir, "servidores.json");
            CargarOInicializar();
        }

        private void CargarOInicializar()
        {
            if (File.Exists(_rutaArchivo))
            {
                try
                {
                    string json = File.ReadAllText(_rutaArchivo, Encoding.UTF8);
                    var cargado = JsonSerializer.Deserialize<CatalogoServidoresArchivo>(json);
                    if (cargado != null && cargado.Servidores.Count > 0)
                    {
                        if (!cargado.Servidores.Any(s => s.EsPrincipal))
                        {
                            cargado.Servidores[0].EsPrincipal = true;
                        }

                        var principalId = cargado.Servidores.First(s => s.EsPrincipal).Id;
                        if (string.IsNullOrWhiteSpace(cargado.ServidorActivoId) ||
                            !cargado.Servidores.Any(s => string.Equals(s.Id, cargado.ServidorActivoId.Trim(), StringComparison.OrdinalIgnoreCase)))
                        {
                            cargado.ServidorActivoId = principalId;
                        }

                        _catalogo = cargado;
                        return;
                    }
                }
                catch
                {
                }
            }

            string? connInicial = _configuration.GetConnectionString("SqlServer");
            if (string.IsNullOrWhiteSpace(connInicial))
            {
                throw new InvalidOperationException("Cadena de conexión 'SqlServer' no configurada.");
            }

            var sqlBuilder = new SqlConnectionStringBuilder(connInicial);
            var principal = new ServidorAlmacenItem
            {
                Id = "principal",
                Nombre = "Servidor Principal",
                Host = sqlBuilder.DataSource,
                BaseDatos = sqlBuilder.InitialCatalog,
                Usuario = sqlBuilder.UserID,
                PasswordCifrado = _protector.Protect(sqlBuilder.Password ?? string.Empty),
                TrustServerCertificate = sqlBuilder.TrustServerCertificate,
                Encrypt = sqlBuilder.Encrypt == SqlConnectionEncryptOption.Mandatory || sqlBuilder.Encrypt == SqlConnectionEncryptOption.Strict,
                NominaDocApiUrl = _configuration["Microservicios:NominaDocApiUrl"],
                EsPrincipal = true,
                FechaCreacionUtc = DateTime.UtcNow
            };

            _catalogo = new CatalogoServidoresArchivo
            {
                ServidorActivoId = principal.Id,
                Servidores = new List<ServidorAlmacenItem> { principal }
            };
            GuardarArchivoSincrono(_catalogo);
        }

        public List<ServidorResumenDto> ListarResumen()
        {
            lock (_memoriaLock)
            {
                string activoId = ObtenerActivoIdSinLock();
                return _catalogo.Servidores
                    .Select(s => MapResumen(s, activoId))
                    .ToList();
            }
        }

        public ServidorResumenDto? ObtenerResumen(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;

            lock (_memoriaLock)
            {
                string activoId = ObtenerActivoIdSinLock();
                var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
                return item == null ? null : MapResumen(item, activoId);
            }
        }

        public ServidorResumenDto? ObtenerActivo()
        {
            lock (_memoriaLock)
            {
                string activoId = ObtenerActivoIdSinLock();
                var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, activoId, StringComparison.OrdinalIgnoreCase))
                    ?? _catalogo.Servidores.FirstOrDefault(s => s.EsPrincipal)
                    ?? _catalogo.Servidores.FirstOrDefault();
                return item == null ? null : MapResumen(item, activoId);
            }
        }

        public string ObtenerActivoId()
        {
            lock (_memoriaLock)
            {
                return ObtenerActivoIdSinLock();
            }
        }

        public bool ExisteServidor(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;

            lock (_memoriaLock)
            {
                return _catalogo.Servidores.Any(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            }
        }

        public string ObtenerPrincipalId()
        {
            lock (_memoriaLock)
            {
                var principal = _catalogo.Servidores.FirstOrDefault(s => s.EsPrincipal)
                    ?? _catalogo.Servidores.FirstOrDefault();
                return principal?.Id ?? "principal";
            }
        }

        public string ConstruirConnectionString(string? serverId = null, int timeoutSegundos = 15)
        {
            ServidorAlmacenItem? seleccionado;
            lock (_memoriaLock)
            {
                string fallbackId = ObtenerActivoIdSinLock();
                string targetId = string.IsNullOrWhiteSpace(serverId) ? fallbackId : serverId.Trim();

                seleccionado = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, targetId, StringComparison.OrdinalIgnoreCase))
                    ?? _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, fallbackId, StringComparison.OrdinalIgnoreCase))
                    ?? _catalogo.Servidores.FirstOrDefault(s => s.EsPrincipal)
                    ?? _catalogo.Servidores.FirstOrDefault();
            }

            if (seleccionado == null)
            {
                throw new InvalidOperationException("No hay servidores SQL configurados.");
            }

            string passwordPlano = _protector.Unprotect(seleccionado.PasswordCifrado);
            return ArmarSqlConnectionString(
                seleccionado.Host,
                seleccionado.BaseDatos,
                seleccionado.Usuario,
                passwordPlano,
                seleccionado.TrustServerCertificate,
                seleccionado.Encrypt,
                timeoutSegundos);
        }

        public string ObtenerNominaDocApiUrl(string? serverId = null)
        {
            string? urlServidor = null;
            lock (_memoriaLock)
            {
                string fallbackId = ObtenerActivoIdSinLock();
                string targetId = string.IsNullOrWhiteSpace(serverId) ? fallbackId : serverId.Trim();

                var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, targetId, StringComparison.OrdinalIgnoreCase))
                    ?? _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, fallbackId, StringComparison.OrdinalIgnoreCase));
                urlServidor = item?.NominaDocApiUrl;
            }

            if (!string.IsNullOrWhiteSpace(urlServidor))
            {
                return urlServidor.Trim().TrimEnd('/');
            }

            return (_configuration["Microservicios:NominaDocApiUrl"] ?? "http://localhost:5000").Trim().TrimEnd('/');
        }

        public async Task<ProbarServidorResponseDto> ProbarConexionAsync(ProbarServidorRequestDto dto)
        {
            string connectionString;
            if (!string.IsNullOrWhiteSpace(dto.Id))
            {
                if (!ExisteServidor(dto.Id))
                {
                    return new ProbarServidorResponseDto
                    {
                        Conectado = false,
                        EsquemaValido = false,
                        Mensaje = "El servidor solicitado no existe."
                    };
                }

                connectionString = ConstruirConnectionString(dto.Id, timeoutSegundos: 5);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(dto.Host) ||
                    string.IsNullOrWhiteSpace(dto.BaseDatos) ||
                    string.IsNullOrWhiteSpace(dto.Usuario) ||
                    string.IsNullOrWhiteSpace(dto.Password))
                {
                    return new ProbarServidorResponseDto
                    {
                        Conectado = false,
                        EsquemaValido = false,
                        Mensaje = "Debes proporcionar Host, BaseDatos, Usuario y Password para probar la conexión."
                    };
                }

                connectionString = ArmarSqlConnectionString(
                    dto.Host,
                    dto.BaseDatos,
                    dto.Usuario,
                    dto.Password,
                    dto.TrustServerCertificate,
                    dto.Encrypt,
                    timeoutSegundos: 5);
            }

            return await EjecutarPruebaSqlAsync(connectionString);
        }

        public async Task<(bool Success, string Message, ServidorResumenDto? Servidor)> CrearAsync(CrearServidorRequestDto dto)
        {
            string nombre = dto.Nombre.Trim();
            string host = dto.Host.Trim();
            string baseDatos = dto.BaseDatos.Trim();
            string usuario = dto.Usuario.Trim();
            string? nominaUrl = string.IsNullOrWhiteSpace(dto.NominaDocApiUrl) ? null : dto.NominaDocApiUrl.Trim().TrimEnd('/');

            if (!string.IsNullOrWhiteSpace(nominaUrl) && !Uri.TryCreate(nominaUrl, UriKind.Absolute, out _))
            {
                return (false, "La URL de NominaDocApi no tiene un formato válido.", null);
            }

            if (dto.ProbarAntesDeGuardar)
            {
                string connPrueba = ArmarSqlConnectionString(host, baseDatos, usuario, dto.Password, dto.TrustServerCertificate, dto.Encrypt, 5);
                var prueba = await EjecutarPruebaSqlAsync(connPrueba);
                if (!prueba.Conectado)
                {
                    return (false, $"No se pudo conectar al servidor SQL: {prueba.Mensaje}", null);
                }
                if (!prueba.EsquemaValido)
                {
                    return (false, prueba.Mensaje, null);
                }
            }

            await _archivoLock.WaitAsync();
            try
            {
                lock (_memoriaLock)
                {
                    if (_catalogo.Servidores.Any(s => string.Equals(s.Nombre, nombre, StringComparison.OrdinalIgnoreCase)))
                    {
                        return (false, $"Ya existe un servidor registrado con el nombre '{nombre}'.", null);
                    }

                    string id = GenerarIdUnico(nombre);
                    var nuevo = new ServidorAlmacenItem
                    {
                        Id = id,
                        Nombre = nombre,
                        Host = host,
                        BaseDatos = baseDatos,
                        Usuario = usuario,
                        PasswordCifrado = _protector.Protect(dto.Password),
                        TrustServerCertificate = dto.TrustServerCertificate,
                        Encrypt = dto.Encrypt,
                        NominaDocApiUrl = nominaUrl,
                        EsPrincipal = false,
                        FechaCreacionUtc = DateTime.UtcNow
                    };

                    _catalogo.Servidores.Add(nuevo);
                    GuardarArchivoSincrono(_catalogo);
                    return (true, "Conexión registrada correctamente.", MapResumen(nuevo, ObtenerActivoIdSinLock()));
                }
            }
            finally
            {
                _archivoLock.Release();
            }
        }

        public async Task<(bool Success, string Message, ServidorResumenDto? Servidor)> ActualizarAsync(string id, ActualizarServidorRequestDto dto)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return (false, "El ID del servidor es obligatorio.", null);
            }

            string nombre = dto.Nombre.Trim();
            string host = dto.Host.Trim();
            string baseDatos = dto.BaseDatos.Trim();
            string usuario = dto.Usuario.Trim();
            string? nominaUrl = string.IsNullOrWhiteSpace(dto.NominaDocApiUrl) ? null : dto.NominaDocApiUrl.Trim().TrimEnd('/');

            if (!string.IsNullOrWhiteSpace(nominaUrl) && !Uri.TryCreate(nominaUrl, UriKind.Absolute, out _))
            {
                return (false, "La URL de NominaDocApi no tiene un formato válido.", null);
            }

            string passwordPlano;
            lock (_memoriaLock)
            {
                var actual = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
                if (actual == null)
                {
                    return (false, "Servidor no encontrado.", null);
                }

                passwordPlano = !string.IsNullOrEmpty(dto.Password)
                    ? dto.Password
                    : _protector.Unprotect(actual.PasswordCifrado);
            }

            if (dto.ProbarAntesDeGuardar)
            {
                string connPrueba = ArmarSqlConnectionString(host, baseDatos, usuario, passwordPlano, dto.TrustServerCertificate, dto.Encrypt, 5);
                var prueba = await EjecutarPruebaSqlAsync(connPrueba);
                if (!prueba.Conectado || !prueba.EsquemaValido)
                {
                    return (false, prueba.Mensaje, null);
                }
            }

            await _archivoLock.WaitAsync();
            try
            {
                lock (_memoriaLock)
                {
                    var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (item == null)
                    {
                        return (false, "Servidor no encontrado.", null);
                    }

                    bool nombreDuplicado = _catalogo.Servidores.Any(s =>
                        !string.Equals(s.Id, item.Id, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(s.Nombre, nombre, StringComparison.OrdinalIgnoreCase));

                    if (nombreDuplicado)
                    {
                        return (false, $"Ya existe otro servidor con el nombre '{nombre}'.", null);
                    }

                    item.Nombre = nombre;
                    item.Host = host;
                    item.BaseDatos = baseDatos;
                    item.Usuario = usuario;
                    if (!string.IsNullOrEmpty(dto.Password))
                    {
                        item.PasswordCifrado = _protector.Protect(dto.Password);
                    }
                    item.TrustServerCertificate = dto.TrustServerCertificate;
                    item.Encrypt = dto.Encrypt;
                    item.NominaDocApiUrl = nominaUrl;

                    GuardarArchivoSincrono(_catalogo);
                    return (true, "Conexión actualizada correctamente.", MapResumen(item, ObtenerActivoIdSinLock()));
                }
            }
            finally
            {
                _archivoLock.Release();
            }
        }

        public async Task<(bool Success, string Message, ServidorResumenDto? Servidor)> ActivarAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return (false, "El ID del servidor es obligatorio.", null);
            }

            await _archivoLock.WaitAsync();
            try
            {
                lock (_memoriaLock)
                {
                    var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (item == null)
                    {
                        return (false, "Servidor no encontrado.", null);
                    }

                    _catalogo.ServidorActivoId = item.Id;
                    GuardarArchivoSincrono(_catalogo);
                    return (true, $"Ahora usando '{item.Nombre}' ({item.Host}) para todos.", MapResumen(item, item.Id));
                }
            }
            finally
            {
                _archivoLock.Release();
            }
        }

        public async Task<(bool Success, string Message)> EliminarAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return (false, "El ID del servidor es obligatorio.");
            }

            await _archivoLock.WaitAsync();
            try
            {
                lock (_memoriaLock)
                {
                    var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (item == null)
                    {
                        return (false, "Servidor no encontrado.");
                    }

                    if (item.EsPrincipal)
                    {
                        return (false, "No se puede eliminar el servidor principal.");
                    }

                    bool eraActivo = string.Equals(_catalogo.ServidorActivoId, item.Id, StringComparison.OrdinalIgnoreCase);
                    _catalogo.Servidores.Remove(item);

                    if (eraActivo)
                    {
                        _catalogo.ServidorActivoId = _catalogo.Servidores.FirstOrDefault(s => s.EsPrincipal)?.Id
                            ?? _catalogo.Servidores.FirstOrDefault()?.Id;
                    }

                    GuardarArchivoSincrono(_catalogo);
                    return (true, "Conexión eliminada correctamente.");
                }
            }
            finally
            {
                _archivoLock.Release();
            }
        }

        private string ObtenerActivoIdSinLock()
        {
            if (!string.IsNullOrWhiteSpace(_catalogo.ServidorActivoId) &&
                _catalogo.Servidores.Any(s => string.Equals(s.Id, _catalogo.ServidorActivoId.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return _catalogo.ServidorActivoId.Trim();
            }

            var principal = _catalogo.Servidores.FirstOrDefault(s => s.EsPrincipal)
                ?? _catalogo.Servidores.FirstOrDefault();
            return principal?.Id ?? "principal";
        }

        private async Task<ProbarServidorResponseDto> EjecutarPruebaSqlAsync(string connectionString)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var conn = new SqlConnection(connectionString);
                await conn.OpenAsync();

                const string sqlCheck = @"
                    SELECT
                        DB_NAME() AS BaseDatosActual,
                        CAST(SERVERPROPERTY('ProductVersion') AS NVARCHAR(100)) AS VersionSql,
                        CASE WHEN OBJECT_ID('dbo.AMN', 'U') IS NOT NULL THEN 1 ELSE 0 END AS TieneAmn;";

                using var cmd = new SqlCommand(sqlCheck, conn);
                cmd.CommandTimeout = 5;
                using var reader = await cmd.ExecuteReaderAsync();

                string dbDetectada = string.Empty;
                string versionSql = string.Empty;
                bool tieneAmn = false;

                if (await reader.ReadAsync())
                {
                    dbDetectada = reader["BaseDatosActual"]?.ToString() ?? string.Empty;
                    versionSql = reader["VersionSql"]?.ToString() ?? string.Empty;
                    tieneAmn = Convert.ToInt32(reader["TieneAmn"]) == 1;
                }

                stopwatch.Stop();

                return new ProbarServidorResponseDto
                {
                    Conectado = true,
                    EsquemaValido = tieneAmn,
                    LatenciaMs = stopwatch.ElapsedMilliseconds,
                    BaseDatosDetectada = dbDetectada,
                    ServidorVersion = versionSql,
                    Mensaje = tieneAmn
                        ? "Conexión SQL y esquema verificados correctamente."
                        : $"La conexión a '{dbDetectada}' respondió, pero no contiene la tabla 'AMN' requerida."
                };
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                return new ProbarServidorResponseDto
                {
                    Conectado = false,
                    EsquemaValido = false,
                    LatenciaMs = stopwatch.ElapsedMilliseconds,
                    Mensaje = ex.Message
                };
            }
        }

        private static string ArmarSqlConnectionString(
            string host,
            string baseDatos,
            string usuario,
            string password,
            bool trustServerCertificate,
            bool encrypt,
            int timeoutSegundos)
        {
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = host.Trim(),
                InitialCatalog = baseDatos.Trim(),
                UserID = usuario.Trim(),
                Password = password,
                TrustServerCertificate = trustServerCertificate,
                Encrypt = encrypt ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional,
                ConnectTimeout = timeoutSegundos
            };

            return builder.ConnectionString;
        }

        private string GenerarIdUnico(string nombre)
        {
            var sb = new StringBuilder();
            foreach (char c in nombre.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                }
                else if (sb.Length > 0 && sb[^1] != '-')
                {
                    sb.Append('-');
                }
            }

            string slug = sb.ToString().Trim('-');
            if (string.IsNullOrWhiteSpace(slug))
            {
                slug = "srv";
            }
            if (slug.Length > 24)
            {
                slug = slug.Substring(0, 24).TrimEnd('-');
            }

            string candidato = slug;
            int sufijo = 2;
            while (_catalogo.Servidores.Any(s => string.Equals(s.Id, candidato, StringComparison.OrdinalIgnoreCase)))
            {
                candidato = $"{slug}-{sufijo}";
                sufijo++;
            }

            return candidato;
        }

        private void GuardarArchivoSincrono(CatalogoServidoresArchivo catalogo)
        {
            string json = JsonSerializer.Serialize(catalogo, new JsonSerializerOptions { WriteIndented = true });
            string tempPath = _rutaArchivo + ".tmp";
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, _rutaArchivo, overwrite: true);
        }

        private static ServidorResumenDto MapResumen(ServidorAlmacenItem item, string activoId)
        {
            return new ServidorResumenDto
            {
                Id = item.Id,
                Nombre = item.Nombre,
                Host = item.Host,
                BaseDatos = item.BaseDatos,
                Usuario = item.Usuario,
                NominaDocApiUrl = item.NominaDocApiUrl,
                TrustServerCertificate = item.TrustServerCertificate,
                Encrypt = item.Encrypt,
                EsPrincipal = item.EsPrincipal,
                EsActivo = string.Equals(item.Id, activoId, StringComparison.OrdinalIgnoreCase),
                FechaCreacionUtc = item.FechaCreacionUtc
            };
        }
    }
}
