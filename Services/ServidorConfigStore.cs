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
        List<ServidorResumenDto> ListarResumen(string? ambito = null);
        ServidorResumenDto? ObtenerResumen(string id);
        ServidorResumenDto? ObtenerActivo(string? ambito = AmbitosServidor.Pwa);
        string ObtenerActivoId(string? ambito = AmbitosServidor.Pwa);
        string ObtenerPrincipalId(string? ambito = AmbitosServidor.Pwa);
        bool ExisteServidor(string id);
        string ConstruirConnectionString(string? serverId = null, int timeoutSegundos = 15, string? ambito = AmbitosServidor.Pwa);
        string ObtenerNominaDocApiUrl(string? serverId = null, string? ambito = AmbitosServidor.Pwa);
        Task<ProbarServidorResponseDto> ProbarConexionAsync(ProbarServidorRequestDto dto);
        Task<(bool Success, string Message, ServidorResumenDto? Servidor)> CrearAsync(CrearServidorRequestDto dto);
        Task<(bool Success, string Message, ServidorResumenDto? Servidor)> ActualizarAsync(string id, ActualizarServidorRequestDto dto);
        Task<(bool Success, string Message, ServidorResumenDto? Servidor)> ActivarAsync(string id, string? ambito = null);
        Task<(bool Success, string Message)> EliminarAsync(string id);
        Task<(bool Success, string Message, EjecutarEstructuraResponseDto? Data)> EjecutarEstructuraAsync(string id);
    }

    public class ServidorConfigStore : IServidorConfigStore
    {
        private sealed class ServidorAlmacenItem
        {
            public string Id { get; set; } = string.Empty;
            public string Ambito { get; set; } = AmbitosServidor.Pwa;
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
            public string? ServidorActivoPwaId { get; set; }
            public string? ServidorActivoEscritorioId { get; set; }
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
                        bool modificado = NormalizarCatalogoMigrado(cargado);
                        _catalogo = cargado;
                        if (modificado)
                        {
                            GuardarArchivoSincrono(_catalogo);
                        }
                        return;
                    }
                }
                catch
                {
                }
            }

            string? connPwa = _configuration.GetConnectionString("SqlServer");
            if (string.IsNullOrWhiteSpace(connPwa))
            {
                throw new InvalidOperationException("Cadena de conexión 'SqlServer' no configurada.");
            }

            string connEscritorio = _configuration.GetConnectionString("EscritorioSqlServer") ?? connPwa;

            var principalPwa = CrearItemInicial("principal", AmbitosServidor.Pwa, "Servidor Principal PWA", connPwa);
            var principalEscritorio = CrearItemInicial("principal-escritorio", AmbitosServidor.Escritorio, "Servidor Principal Escritorio", connEscritorio);

            _catalogo = new CatalogoServidoresArchivo
            {
                ServidorActivoPwaId = principalPwa.Id,
                ServidorActivoEscritorioId = principalEscritorio.Id,
                Servidores = new List<ServidorAlmacenItem> { principalPwa, principalEscritorio }
            };
            GuardarArchivoSincrono(_catalogo);
        }

        private bool NormalizarCatalogoMigrado(CatalogoServidoresArchivo catalogo)
        {
            bool modificado = false;

            foreach (var srv in catalogo.Servidores)
            {
                var ambitoNorm = AmbitosServidor.Normalizar(srv.Ambito);
                if (!string.Equals(srv.Ambito, ambitoNorm, StringComparison.Ordinal))
                {
                    srv.Ambito = ambitoNorm;
                    modificado = true;
                }
            }

            var pwaList = catalogo.Servidores.Where(s => s.Ambito == AmbitosServidor.Pwa).ToList();
            if (pwaList.Count == 0)
            {
                string? connPwa = _configuration.GetConnectionString("SqlServer");
                if (!string.IsNullOrWhiteSpace(connPwa))
                {
                    var nuevoPwa = CrearItemInicial("principal", AmbitosServidor.Pwa, "Servidor Principal PWA", connPwa);
                    catalogo.Servidores.Insert(0, nuevoPwa);
                    pwaList.Add(nuevoPwa);
                    modificado = true;
                }
            }
            else if (!pwaList.Any(s => s.EsPrincipal))
            {
                pwaList[0].EsPrincipal = true;
                modificado = true;
            }

            var escList = catalogo.Servidores.Where(s => s.Ambito == AmbitosServidor.Escritorio).ToList();
            if (escList.Count == 0)
            {
                string? connEsc = _configuration.GetConnectionString("EscritorioSqlServer");
                ServidorAlmacenItem nuevoEsc;
                if (!string.IsNullOrWhiteSpace(connEsc))
                {
                    nuevoEsc = CrearItemInicial("principal-escritorio", AmbitosServidor.Escritorio, "Servidor Principal Escritorio", connEsc);
                }
                else
                {
                    var basePwa = pwaList.FirstOrDefault(s => s.EsPrincipal) ?? catalogo.Servidores[0];
                    nuevoEsc = new ServidorAlmacenItem
                    {
                        Id = catalogo.Servidores.Any(s => string.Equals(s.Id, "principal-escritorio", StringComparison.OrdinalIgnoreCase))
                            ? GenerarIdUnicoEnLista(catalogo.Servidores, "principal-escritorio")
                            : "principal-escritorio",
                        Ambito = AmbitosServidor.Escritorio,
                        Nombre = "Servidor Principal Escritorio",
                        Host = basePwa.Host,
                        BaseDatos = basePwa.BaseDatos,
                        Usuario = basePwa.Usuario,
                        PasswordCifrado = basePwa.PasswordCifrado,
                        TrustServerCertificate = basePwa.TrustServerCertificate,
                        Encrypt = basePwa.Encrypt,
                        NominaDocApiUrl = basePwa.NominaDocApiUrl,
                        EsPrincipal = true,
                        FechaCreacionUtc = DateTime.UtcNow
                    };
                }

                catalogo.Servidores.Add(nuevoEsc);
                escList.Add(nuevoEsc);
                modificado = true;
            }
            else if (!escList.Any(s => s.EsPrincipal))
            {
                escList[0].EsPrincipal = true;
                modificado = true;
            }

            if (string.IsNullOrWhiteSpace(catalogo.ServidorActivoPwaId) && !string.IsNullOrWhiteSpace(catalogo.ServidorActivoId))
            {
                catalogo.ServidorActivoPwaId = catalogo.ServidorActivoId;
                modificado = true;
            }

            if (catalogo.ServidorActivoId != null)
            {
                catalogo.ServidorActivoId = null;
                modificado = true;
            }

            if (string.IsNullOrWhiteSpace(catalogo.ServidorActivoPwaId) ||
                !pwaList.Any(s => string.Equals(s.Id, catalogo.ServidorActivoPwaId.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                catalogo.ServidorActivoPwaId = (pwaList.FirstOrDefault(s => s.EsPrincipal) ?? pwaList[0]).Id;
                modificado = true;
            }

            if (string.IsNullOrWhiteSpace(catalogo.ServidorActivoEscritorioId) ||
                !escList.Any(s => string.Equals(s.Id, catalogo.ServidorActivoEscritorioId.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                catalogo.ServidorActivoEscritorioId = (escList.FirstOrDefault(s => s.EsPrincipal) ?? escList[0]).Id;
                modificado = true;
            }

            return modificado;
        }

        private ServidorAlmacenItem CrearItemInicial(string id, string ambito, string nombre, string connectionString)
        {
            var sqlBuilder = new SqlConnectionStringBuilder(connectionString);
            return new ServidorAlmacenItem
            {
                Id = id,
                Ambito = ambito,
                Nombre = nombre,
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
        }

        public List<ServidorResumenDto> ListarResumen(string? ambito = null)
        {
            lock (_memoriaLock)
            {
                string? filtroAmbito = string.IsNullOrWhiteSpace(ambito) ? null : AmbitosServidor.Normalizar(ambito);
                string activoPwa = ObtenerActivoIdSinLock(AmbitosServidor.Pwa);
                string activoEsc = ObtenerActivoIdSinLock(AmbitosServidor.Escritorio);

                return _catalogo.Servidores
                    .Where(s => filtroAmbito == null || string.Equals(s.Ambito, filtroAmbito, StringComparison.OrdinalIgnoreCase))
                    .Select(s => MapResumen(s, string.Equals(s.Ambito, AmbitosServidor.Escritorio, StringComparison.OrdinalIgnoreCase) ? activoEsc : activoPwa))
                    .ToList();
            }
        }

        public ServidorResumenDto? ObtenerResumen(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;

            lock (_memoriaLock)
            {
                var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
                if (item == null) return null;

                string activoId = ObtenerActivoIdSinLock(item.Ambito);
                return MapResumen(item, activoId);
            }
        }

        public ServidorResumenDto? ObtenerActivo(string? ambito = AmbitosServidor.Pwa)
        {
            lock (_memoriaLock)
            {
                string ambitoNorm = AmbitosServidor.Normalizar(ambito);
                string activoId = ObtenerActivoIdSinLock(ambitoNorm);
                var item = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, activoId, StringComparison.OrdinalIgnoreCase))
                    ?? _catalogo.Servidores.FirstOrDefault(s => s.Ambito == ambitoNorm && s.EsPrincipal)
                    ?? _catalogo.Servidores.FirstOrDefault(s => s.Ambito == ambitoNorm)
                    ?? _catalogo.Servidores.FirstOrDefault();
                return item == null ? null : MapResumen(item, activoId);
            }
        }

        public string ObtenerActivoId(string? ambito = AmbitosServidor.Pwa)
        {
            lock (_memoriaLock)
            {
                return ObtenerActivoIdSinLock(AmbitosServidor.Normalizar(ambito));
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

        public string ObtenerPrincipalId(string? ambito = AmbitosServidor.Pwa)
        {
            lock (_memoriaLock)
            {
                string ambitoNorm = AmbitosServidor.Normalizar(ambito);
                var principal = _catalogo.Servidores.FirstOrDefault(s => s.Ambito == ambitoNorm && s.EsPrincipal)
                    ?? _catalogo.Servidores.FirstOrDefault(s => s.Ambito == ambitoNorm)
                    ?? _catalogo.Servidores.FirstOrDefault(s => s.EsPrincipal)
                    ?? _catalogo.Servidores.FirstOrDefault();
                return principal?.Id ?? (ambitoNorm == AmbitosServidor.Escritorio ? "principal-escritorio" : "principal");
            }
        }

        public string ConstruirConnectionString(string? serverId = null, int timeoutSegundos = 15, string? ambito = AmbitosServidor.Pwa)
        {
            ServidorAlmacenItem? seleccionado;
            lock (_memoriaLock)
            {
                string ambitoNorm = AmbitosServidor.Normalizar(ambito);
                string fallbackId = ObtenerActivoIdSinLock(ambitoNorm);
                string targetId = string.IsNullOrWhiteSpace(serverId) ? fallbackId : serverId.Trim();

                seleccionado = _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, targetId, StringComparison.OrdinalIgnoreCase))
                    ?? _catalogo.Servidores.FirstOrDefault(s => string.Equals(s.Id, fallbackId, StringComparison.OrdinalIgnoreCase))
                    ?? _catalogo.Servidores.FirstOrDefault(s => s.Ambito == ambitoNorm && s.EsPrincipal)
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

        public string ObtenerNominaDocApiUrl(string? serverId = null, string? ambito = AmbitosServidor.Pwa)
        {
            string? urlServidor = null;
            lock (_memoriaLock)
            {
                string ambitoNorm = AmbitosServidor.Normalizar(ambito);
                string fallbackId = ObtenerActivoIdSinLock(ambitoNorm);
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
            string ambito = AmbitosServidor.Normalizar(dto.Ambito);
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
                    if (_catalogo.Servidores.Any(s =>
                        string.Equals(s.Ambito, ambito, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(s.Nombre, nombre, StringComparison.OrdinalIgnoreCase)))
                    {
                        return (false, $"Ya existe una conexión registrada con el nombre '{nombre}' en {ambito.ToUpperInvariant()}.", null);
                    }

                    string id = GenerarIdUnicoEnLista(_catalogo.Servidores, $"{ambito}-{nombre}");
                    var nuevo = new ServidorAlmacenItem
                    {
                        Id = id,
                        Ambito = ambito,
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
                    return (true, "Conexión registrada correctamente.", MapResumen(nuevo, ObtenerActivoIdSinLock(ambito)));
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
                        string.Equals(s.Ambito, item.Ambito, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(s.Id, item.Id, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(s.Nombre, nombre, StringComparison.OrdinalIgnoreCase));

                    if (nombreDuplicado)
                    {
                        return (false, $"Ya existe otra conexión con el nombre '{nombre}' en {item.Ambito.ToUpperInvariant()}.", null);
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
                    return (true, "Conexión actualizada correctamente.", MapResumen(item, ObtenerActivoIdSinLock(item.Ambito)));
                }
            }
            finally
            {
                _archivoLock.Release();
            }
        }

        public async Task<(bool Success, string Message, ServidorResumenDto? Servidor)> ActivarAsync(string id, string? ambito = null)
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

                    if (!string.IsNullOrWhiteSpace(ambito))
                    {
                        string ambitoSolicitado = AmbitosServidor.Normalizar(ambito);
                        if (!string.Equals(item.Ambito, ambitoSolicitado, StringComparison.OrdinalIgnoreCase))
                        {
                            return (false, $"La conexión '{item.Nombre}' pertenece al ámbito '{item.Ambito}' y no a '{ambitoSolicitado}'.", null);
                        }
                    }

                    if (string.Equals(item.Ambito, AmbitosServidor.Escritorio, StringComparison.OrdinalIgnoreCase))
                    {
                        _catalogo.ServidorActivoEscritorioId = item.Id;
                    }
                    else
                    {
                        _catalogo.ServidorActivoPwaId = item.Id;
                    }

                    GuardarArchivoSincrono(_catalogo);
                    string etiqueta = item.Ambito == AmbitosServidor.Escritorio ? "Escritorio" : "PWA";
                    return (true, $"Conexión {etiqueta} cambiada a '{item.Nombre}' ({item.Host}).", MapResumen(item, item.Id));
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
                        return (false, "No se puede eliminar la conexión principal.");
                    }

                    string ambitoItem = item.Ambito;
                    bool eraActivoEscritorio = ambitoItem == AmbitosServidor.Escritorio &&
                        string.Equals(_catalogo.ServidorActivoEscritorioId, item.Id, StringComparison.OrdinalIgnoreCase);
                    bool eraActivoPwa = ambitoItem == AmbitosServidor.Pwa &&
                        string.Equals(_catalogo.ServidorActivoPwaId, item.Id, StringComparison.OrdinalIgnoreCase);

                    _catalogo.Servidores.Remove(item);

                    if (eraActivoEscritorio)
                    {
                        _catalogo.ServidorActivoEscritorioId = _catalogo.Servidores
                            .FirstOrDefault(s => s.Ambito == AmbitosServidor.Escritorio && s.EsPrincipal)?.Id
                            ?? _catalogo.Servidores.FirstOrDefault(s => s.Ambito == AmbitosServidor.Escritorio)?.Id;
                    }

                    if (eraActivoPwa)
                    {
                        _catalogo.ServidorActivoPwaId = _catalogo.Servidores
                            .FirstOrDefault(s => s.Ambito == AmbitosServidor.Pwa && s.EsPrincipal)?.Id
                            ?? _catalogo.Servidores.FirstOrDefault(s => s.Ambito == AmbitosServidor.Pwa)?.Id;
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

        private string ObtenerActivoIdSinLock(string ambitoNorm)
        {
            string? activoId = ambitoNorm == AmbitosServidor.Escritorio
                ? _catalogo.ServidorActivoEscritorioId
                : _catalogo.ServidorActivoPwaId;

            if (!string.IsNullOrWhiteSpace(activoId) &&
                _catalogo.Servidores.Any(s =>
                    string.Equals(s.Ambito, ambitoNorm, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(s.Id, activoId.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return activoId.Trim();
            }

            var principal = _catalogo.Servidores.FirstOrDefault(s => s.Ambito == ambitoNorm && s.EsPrincipal)
                ?? _catalogo.Servidores.FirstOrDefault(s => s.Ambito == ambitoNorm)
                ?? _catalogo.Servidores.FirstOrDefault(s => s.EsPrincipal)
                ?? _catalogo.Servidores.FirstOrDefault();

            return principal?.Id ?? (ambitoNorm == AmbitosServidor.Escritorio ? "principal-escritorio" : "principal");
        }

        private sealed record ColumnaEstructuraDefinicion(
            string Nombre,
            string DefinicionAlterSql,
            string? DefinicionAlterLongitudSql = null,
            int? LongitudMaximaEsperada = null);

        private sealed record TablaEstructuraDefinicion(
            string Nombre,
            ColumnaEstructuraDefinicion[] Columnas);

        private static readonly TablaEstructuraDefinicion[] TablasEstructuraRequeridas =
        {
            new(
                "AMN_Biometria_Fisica",
                new[]
                {
                    new ColumnaEstructuraDefinicion("Numero", "int NOT NULL DEFAULT (0)"),
                    new ColumnaEstructuraDefinicion("RFC", "varchar(13) NOT NULL DEFAULT ('')", "varchar(13) NOT NULL", 13),
                    new ColumnaEstructuraDefinicion("Template", "varbinary(max) NOT NULL DEFAULT (0x)"),
                    new ColumnaEstructuraDefinicion("Fecha_Alta", "varchar(30) NOT NULL DEFAULT ('')", "varchar(30) NOT NULL", 30),
                    new ColumnaEstructuraDefinicion("Baja", "varchar(1) NOT NULL DEFAULT ('')", "varchar(1) NOT NULL", 1)
                })
        };

        public async Task<(bool Success, string Message, EjecutarEstructuraResponseDto? Data)> EjecutarEstructuraAsync(string id)
        {
            var servidor = ObtenerResumen(id);
            if (servidor == null)
            {
                return (false, "El servidor seleccionado no existe.", null);
            }

            string connectionString = ConstruirConnectionString(servidor.Id, timeoutSegundos: 15, ambito: servidor.Ambito);
            var respuesta = new EjecutarEstructuraResponseDto
            {
                ServidorId = servidor.Id,
                ServidorNombre = servidor.Nombre,
                BaseDatos = servidor.BaseDatos
            };

            try
            {
                using var conn = new SqlConnection(connectionString);
                await conn.OpenAsync();

                var columnasExistentes = await ObtenerColumnasExistentesAsync(conn);
                int tablasCreadas = 0;
                int columnasAgregadas = 0;
                int columnasActualizadas = 0;

                foreach (var tablaDef in TablasEstructuraRequeridas)
                {
                    if (tablaDef.Columnas.Length == 0)
                    {
                        continue;
                    }

                    const string queryExisteTabla = "SELECT CASE WHEN OBJECT_ID(@NombreTabla, 'U') IS NOT NULL THEN 1 ELSE 0 END";
                    using var cmdExisteTabla = new SqlCommand(queryExisteTabla, conn);
                    cmdExisteTabla.Parameters.AddWithValue("@NombreTabla", $"dbo.{tablaDef.Nombre}");
                    bool tablaYaExiste = Convert.ToInt32(await cmdExisteTabla.ExecuteScalarAsync()) == 1;

                    if (!tablaYaExiste)
                    {
                        var primeraCol = tablaDef.Columnas[0];
                        string sqlCreate = $"CREATE TABLE dbo.[{tablaDef.Nombre}] ([{primeraCol.Nombre}] {primeraCol.DefinicionAlterSql});";
                        using (var cmdCreate = new SqlCommand(sqlCreate, conn) { CommandTimeout = 60 })
                        {
                            await cmdCreate.ExecuteNonQueryAsync();
                        }

                        for (int i = 1; i < tablaDef.Columnas.Length; i++)
                        {
                            var col = tablaDef.Columnas[i];
                            string sqlAdd = $"ALTER TABLE dbo.[{tablaDef.Nombre}] ADD [{col.Nombre}] {col.DefinicionAlterSql};";
                            using var cmdAdd = new SqlCommand(sqlAdd, conn) { CommandTimeout = 60 };
                            await cmdAdd.ExecuteNonQueryAsync();
                        }

                        tablasCreadas++;
                        respuesta.Resultados.Add(new EstructuraTablaResultadoDto
                        {
                            Tabla = tablaDef.Nombre,
                            Estado = "Creada",
                            Mensaje = $"Tabla {tablaDef.Nombre} creada con ÉXITO en '{servidor.BaseDatos}' ({tablaDef.Columnas.Length} columnas)."
                        });
                        continue;
                    }

                    int agregadasTabla = 0;
                    int actualizadasTabla = 0;

                    foreach (var col in tablaDef.Columnas)
                    {
                        var key = (Tabla: tablaDef.Nombre, Columna: col.Nombre);
                        if (!columnasExistentes.TryGetValue(key, out int? maxLenActual))
                        {
                            string sqlAdd = $"ALTER TABLE dbo.[{tablaDef.Nombre}] ADD [{col.Nombre}] {col.DefinicionAlterSql};";
                            using var cmdAdd = new SqlCommand(sqlAdd, conn) { CommandTimeout = 60 };
                            await cmdAdd.ExecuteNonQueryAsync();

                            columnasExistentes[key] = col.LongitudMaximaEsperada;
                            columnasAgregadas++;
                            agregadasTabla++;
                            respuesta.Resultados.Add(new EstructuraTablaResultadoDto
                            {
                                Tabla = $"{tablaDef.Nombre}.{col.Nombre}",
                                Estado = "Col. agregada",
                                Mensaje = $"Columna '{col.Nombre}' agregada con ÉXITO a '{tablaDef.Nombre}'."
                            });
                        }
                        else if (col.LongitudMaximaEsperada.HasValue &&
                                 !string.IsNullOrWhiteSpace(col.DefinicionAlterLongitudSql) &&
                                 maxLenActual.HasValue &&
                                 maxLenActual.Value > 0 &&
                                 col.LongitudMaximaEsperada.Value > maxLenActual.Value)
                        {
                            string sqlAlter = $"ALTER TABLE dbo.[{tablaDef.Nombre}] ALTER COLUMN [{col.Nombre}] {col.DefinicionAlterLongitudSql};";
                            using var cmdAlter = new SqlCommand(sqlAlter, conn) { CommandTimeout = 60 };
                            await cmdAlter.ExecuteNonQueryAsync();

                            columnasExistentes[key] = col.LongitudMaximaEsperada;
                            columnasActualizadas++;
                            actualizadasTabla++;
                            respuesta.Resultados.Add(new EstructuraTablaResultadoDto
                            {
                                Tabla = $"{tablaDef.Nombre}.{col.Nombre}",
                                Estado = "Col. ampliada",
                                Mensaje = $"Columna '{col.Nombre}' ampliada de {maxLenActual.Value} a {col.LongitudMaximaEsperada.Value} en '{tablaDef.Nombre}'."
                            });
                        }
                    }

                    if (agregadasTabla == 0 && actualizadasTabla == 0)
                    {
                        respuesta.Resultados.Add(new EstructuraTablaResultadoDto
                        {
                            Tabla = tablaDef.Nombre,
                            Estado = "Ya existe",
                            Mensaje = $"La tabla {tablaDef.Nombre} y sus {tablaDef.Columnas.Length} columnas ya existen en '{servidor.BaseDatos}'."
                        });
                    }
                }

                string resumen;
                if (tablasCreadas > 0 || columnasAgregadas > 0 || columnasActualizadas > 0)
                {
                    var partes = new List<string>();
                    if (tablasCreadas > 0) partes.Add($"{tablasCreadas} tabla(s) creada(s)");
                    if (columnasAgregadas > 0) partes.Add($"{columnasAgregadas} columna(s) agregada(s)");
                    if (columnasActualizadas > 0) partes.Add($"{columnasActualizadas} columna(s) ampliada(s)");
                    resumen = $"ÉXITO en '{servidor.BaseDatos}': {string.Join(", ", partes)}.";
                }
                else
                {
                    resumen = $"La estructura ya estaba actualizada en '{servidor.BaseDatos}' (sin cambios pendientes).";
                }

                return (true, resumen, respuesta);
            }
            catch (Exception ex)
            {
                return (false, $"Error al ejecutar estructura en '{servidor.Nombre}': {ex.Message}", null);
            }
        }

        private static async Task<Dictionary<(string Tabla, string Columna), int?>> ObtenerColumnasExistentesAsync(SqlConnection conn)
        {
            const string sqlColumnas = @"
                SELECT TABLE_NAME, COLUMN_NAME, CHARACTER_MAXIMUM_LENGTH
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = 'dbo';";

            var mapa = new Dictionary<(string Tabla, string Columna), int?>(TablaColumnaComparer.Instance);
            using var cmd = new SqlCommand(sqlColumnas, conn);
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                string tabla = reader.GetString(0);
                string columna = reader.GetString(1);
                int? maxLen = reader.IsDBNull(2) ? null : reader.GetInt32(2);
                mapa[(tabla, columna)] = maxLen;
            }

            return mapa;
        }

        private sealed class TablaColumnaComparer : IEqualityComparer<(string Tabla, string Columna)>
        {
            public static readonly TablaColumnaComparer Instance = new();

            public bool Equals((string Tabla, string Columna) x, (string Tabla, string Columna) y) =>
                string.Equals(x.Tabla, y.Tabla, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Columna, y.Columna, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode((string Tabla, string Columna) obj) =>
                HashCode.Combine(
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Tabla),
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Columna));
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

        private static string GenerarIdUnicoEnLista(List<ServidorAlmacenItem> existentes, string nombre)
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
            if (slug.Length > 28)
            {
                slug = slug.Substring(0, 28).TrimEnd('-');
            }

            string candidato = slug;
            int sufijo = 2;
            while (existentes.Any(s => string.Equals(s.Id, candidato, StringComparison.OrdinalIgnoreCase)))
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
                Ambito = item.Ambito,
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
