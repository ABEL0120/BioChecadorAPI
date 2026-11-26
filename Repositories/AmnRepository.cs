using BioChecadorAPI.Data;
using BioChecadorAPI.DTOs;
using BioChecadorAPI.Helpers;
using BioChecadorAPI.Models;
using Dapper;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using static BioChecadorAPI.Helpers.AuthHelper;
using static BioChecadorAPI.Helpers.BDHelper;
using static BioChecadorAPI.Helpers.ChecadorHelper;

namespace BioChecadorAPI.Repositories
{
    public interface IAmnRepository
    {
        Task<EstadoEmpleadoResponseDto?> ConsultarEstadoPorRfcAsync(string rfc, string dispositivoNombre);
        Task<bool> GuardarBiometriaAsync(string rfc, string credentialId, byte[] publicKey, string dispositivoNombre, string userAgent);
        Task<bool> InsertarChecadaAsync(string rfc, int numeroCompania, decimal latitud, decimal longitud, string userAgent, string dispositivoNombre, string tipoMovimiento, int numeroEmpleado, DateTime entradaChecada);
        Task<bool> ValidarCredencialBiometricaAsync(string rfc, string credentialId);
        Task<string> ObtenerUltimoMovimientoHoyAsync(string rfc);
        Task<HistoricoAMNResponse[]> ObtenerHistoricoAmnAsync(HistoricoAMNDto dto);
        Task<string> EnviarSolicitudAsync(SolicitudCreacionDto dto);
        Task<bool> ConsultarExistenciaSolicitud(SolicitudCreacionDto dto);
        Task<bool> GuardarSuscripcionPushAsync(string rfc, string dispositivoNombre, string subscriptionJson);
        Task<bool> EliminarSuscripcionPushAsync(string rfc, string dispositivoNombre);
        Task<string?> ObtenerSuscripcionPushAsync(string rfc, string dispositivoNombre);
        Task<List<(string Rfc, string Dispositivo, string SubscriptionJson)>> ObtenerSuscripcionesPushActivasAsync();
        Task<PasskeyCredencialDto?> ObtenerCredencialPasskeyPorIdAsync(IEnumerable<string> credentialIds);
        Task ActualizarSignCountPasskeyAsync(int numero, long signCount);
        Task<string> ObtenerUltimoMovimientoDiaAsync(string rfc, string fechaHoy);
        Task<(bool Insertado, int Numero, string FechaHora)> InsertarChecadaChecadorFisicoAsync(string rfc, decimal latitud, decimal longitud, string userAgent, string dispositivoNombre, string tipoMovimiento);
        Task<UltimoMovimientoMovilDto?> ObtenerUltimoMovimientoMovilAsync(int desdeNumero);
    }

    public class AmnRepository : IAmnRepository
    {
        private readonly IDbConnectionData _connectionFactory;

        public AmnRepository(IDbConnectionData connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        public async Task<EstadoEmpleadoResponseDto?> ConsultarEstadoPorRfcAsync(string rfc, string dispositivoNombre)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            const string query = @"SELECT ISNULL(a.M105, '') AS RFC, ISNULL(a.M104, '') AS Nombre, ISNULL(a.Compañia, 0) AS NumeroCompania, ISNULL(c.Razon_Social, '') AS RazonSocial, ISNULL(c.Adicional, '') AS Adicional, ISNULL(c.Latitud, 0) AS LatitudEmpresa, ISNULL(c.Longitud, 0) AS LongitudEmpresa, ISNULL(c.Radio_Tolerancia_Metros, 150) AS RadioToleranciaMetros, ISNULL(c.Inicio_Nomina, '') AS InicioNomina,
            ISNULL((SELECT TOP 1 b.Credential_Id FROM AMN_Biometria b WHERE b.RFC = a.M105 AND b.Dispositivo_Nombre = @dispositivo AND b.Baja = '' ORDER BY b.Numero DESC), '') AS CredentialId, ISNULL(a.Trabajo_Remoto, '') AS TrabajoRemoto, ISNULL(a.M103, '') AS NumeroEmpleado, ISNULL(a.Correo, '') AS Correo, ISNULL(a.Jefe_Inmediato, '') AS Jefe_Inmediato, ISNULL(c.Dias_Minimo_Vacaciones,'') AS Dias_Minimo_Vacaciones, ISNULL(c.Minimo_Vacaciones,'') AS Minimo_Vacaciones, ISNULL(c.Maximo_Vacaciones,'') AS Maximo_Vacaciones, ISNULL(c.RFC, '') AS RFC_Compania,
            t.D147 AS TurnoDescripcion, t.T102 AS TurnoPatron, t.*
            FROM AMN a LEFT JOIN Compañias c ON a.Compañia = c.Numero_Compañia LEFT JOIN Turnos t ON a.Compañia = t.Compañia AND a.M147 = t.M147
            WHERE a.M105 = @rfc AND a.M130 = ''";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc;
            cmd.Parameters.Add("@dispositivo", SqlDbType.VarChar, 150).Value = dispositivoNombre ?? string.Empty;
            await conn.OpenAsync();
            string rfcEncontrado;
            string nombre;
            int numeroCompania;
            string razonSocial;
            string adicional;
            decimal latitudEmpresa;
            decimal longitudEmpresa;
            int radioToleranciaMetros;
            string inicioNomina;
            string credentialId;
            bool tieneBiometria;
            string trabajoRemoto;
            int numeroEmpleado;
            string correoEmpleado;
            int JefeInmediato;
            int Dias_Minimo_Vacaciones;
            int Minimo_Vacaciones;
            int Maximo_Vacaciones;
            string RfcCompañia;
            TurnoDetalleDto? horario = null;

            using (var reader = await cmd.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync())
                {
                    return null;
                }

                rfcEncontrado = reader.GetString(0).Trim();
                nombre = reader.GetString(1).Trim();
                numeroCompania = reader.GetInt32(2);
                razonSocial = DesEncripta(reader.GetString(3).Trim());
                adicional = DesEncripta(reader.GetString(4).Trim());
                latitudEmpresa = reader.GetDecimal(5);
                longitudEmpresa = reader.GetDecimal(6);
                radioToleranciaMetros = reader.GetInt32(7);
                inicioNomina = reader.GetString(8).Trim();
                credentialId = reader.GetString(9).Trim();
                tieneBiometria = !string.IsNullOrWhiteSpace(credentialId);
                trabajoRemoto = reader.GetString(10).Trim();
                numeroEmpleado = ParsearEntero(reader[11]);
                correoEmpleado = reader.GetString(12).Trim();
                JefeInmediato = ParsearEntero(reader[13]);
                Dias_Minimo_Vacaciones = ParsearEntero(reader[14]);
                Minimo_Vacaciones = ParsearEntero(reader[15]);
                Maximo_Vacaciones = ParsearEntero(reader[16]);
                RfcCompañia = DesEncripta(reader.GetString(17));

                if (!reader.IsDBNull(18))
                {
                    horario = MapearTurno(reader, inicioNomina);
                }
            }

            const string queryUltimo = @"SELECT TOP 1 Tipo_Movimiento FROM AMN_Registros_Checador WHERE RFC = @rfc AND CONVERT(date, Fecha_Hora) = CONVERT(date, GETDATE()) ORDER BY Fecha_Hora DESC";
            using var cmdUltimo = new SqlCommand(queryUltimo, conn);
            cmdUltimo.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc;
            var resultUltimo = await cmdUltimo.ExecuteScalarAsync();
            string ultimoMov = resultUltimo?.ToString()?.ToUpperInvariant() ?? string.Empty;

            const string querySalida = @"SELECT CASE WHEN EXISTS (SELECT 1 FROM AMN_Registros_Checador WHERE RFC = @rfc AND CONVERT(date, Fecha_Hora) = CONVERT(date, GETDATE()) AND UPPER(Tipo_Movimiento) LIKE '%SALIDA%') THEN 1 ELSE 0 END";
            using var cmdSalida = new SqlCommand(querySalida, conn);
            cmdSalida.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc;
            var resultSalida = await cmdSalida.ExecuteScalarAsync();
            bool tieneSalidaHoy = (resultSalida as int? ?? Convert.ToInt32(resultSalida ?? 0)) == 1;

            return new EstadoEmpleadoResponseDto
            {
                Existe = true,
                UltimoMovimientoHoy = ultimoMov,
                TieneSalidaHoy = tieneSalidaHoy,
                TieneBiometria = tieneBiometria,
                CredentialId = string.IsNullOrWhiteSpace(credentialId) ? null : credentialId,
                Rfc = rfcEncontrado,
                Nombre = nombre,
                NumeroCompania = numeroCompania,
                RazonSocial = string.IsNullOrWhiteSpace(adicional) ? razonSocial : $"{razonSocial} - {adicional}",
                LatitudEmpresa = latitudEmpresa,
                LongitudEmpresa = longitudEmpresa,
                RadioToleranciaMetros = radioToleranciaMetros,
                TrabajoRemoto = trabajoRemoto,
                NumeroEmpleado = numeroEmpleado,
                CorreoEmpleado = correoEmpleado,
                JefeInmediato = JefeInmediato,
                DiasMinimoVacaciones = Dias_Minimo_Vacaciones,
                MinimoVacaciones = Minimo_Vacaciones,
                MaximoVacaciones = Maximo_Vacaciones,
                RfcCompañia = RfcCompañia,
                Horario = horario
            };
        }

        public async Task<bool> GuardarBiometriaAsync(string rfc, string credentialId, byte[] publicKey, string dispositivoNombre, string userAgent)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            await conn.OpenAsync();
            const string queryUpdate = @"UPDATE AMN_Biometria  SET Baja = '*' WHERE RFC = @rfc AND Dispositivo_Nombre = @dispositivo AND Baja = ''";
            using var cmdU = new SqlCommand(queryUpdate, conn);
            cmdU.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc;
            cmdU.Parameters.Add("@dispositivo", SqlDbType.VarChar, 150).Value = dispositivoNombre ?? string.Empty;
            await cmdU.ExecuteNonQueryAsync();
            int ultimoId = await ObtenerIdMax(conn, "AMN_Biometria");
            const string queryInsert = @"INSERT INTO AMN_Biometria (Numero, RFC, Credential_Id, Public_Key, Sign_Count, Dispositivo_Nombre, Dispositivo_User_Agent, Fecha_Alta, Baja)
            VALUES (@numero, @rfc, @credentialId, @publicKey, 0, @dispositivoNombre, @userAgent, @fecha, '')";
            using var cmd = new SqlCommand(queryInsert, conn);
            cmd.Parameters.Add("@numero", SqlDbType.Int).Value = ultimoId + 1;
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc;
            cmd.Parameters.Add("@credentialId", SqlDbType.VarChar, 255).Value = credentialId;
            cmd.Parameters.Add("@publicKey", SqlDbType.VarBinary, -1).Value = publicKey;
            cmd.Parameters.Add("@dispositivoNombre", SqlDbType.VarChar, 150).Value = dispositivoNombre ?? string.Empty;
            cmd.Parameters.Add("@userAgent", SqlDbType.VarChar, 500).Value = userAgent ?? string.Empty;
            cmd.Parameters.Add("@fecha", SqlDbType.VarChar, 30).Value = FormatearFechaHora(DateTime.Now);
            var rows = await cmd.ExecuteNonQueryAsync();
            return rows > 0;
        }

        public async Task<bool> ValidarCredencialBiometricaAsync(string rfc, string credentialId)
        {
            if (string.IsNullOrWhiteSpace(credentialId))
            {
                return false;
            }

            var limpio = credentialId.Trim();
            var variantes = new HashSet<string>(StringComparer.Ordinal) { limpio };
            try
            {
                string normalizado = limpio.Replace('-', '+').Replace('_', '/');
                switch (normalizado.Length % 4)
                {
                    case 2: normalizado += "=="; break;
                    case 3: normalizado += "="; break;
                }
                var bytes = Convert.FromBase64String(normalizado);
                var base64 = Convert.ToBase64String(bytes);
                var base64Url = base64.TrimEnd('=').Replace('+', '-').Replace('/', '_');
                variantes.Add(base64);
                variantes.Add(base64Url);
            }
            catch
            {
            }

            using var conn = _connectionFactory.CreateConnection();
            const string query = @"SELECT COUNT(1) FROM AMN_Biometria 
            WHERE RFC = @Rfc AND Credential_Id IN @Variantes AND Baja = ''";
            var count = await conn.ExecuteScalarAsync<int>(query, new
            {
                Rfc = rfc,
                Variantes = variantes.ToArray()
            });
            return count > 0;
        }

        public async Task<bool> InsertarChecadaAsync(string rfc, int numeroCompania, decimal latitud, decimal longitud, string userAgent, string dispositivoNombre, string tipoMovimiento, int numeroEmpleado, DateTime entradaChecada)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            await conn.OpenAsync();

            int ultimoId = await ObtenerIdMax(conn, "AMN_Registros_Checador");

            const string query = @"INSERT INTO AMN_Registros_Checador  (Numero, RFC, Numero_Compañia, Fecha_Hora, Latitud, Longitud, Dispositivo_User_Agent, Dispositivo_Nombre, Tipo_Movimiento, Firma_Valida, Fecha_Hora_Registro) 
            VALUES (@numero, @rfc, @compania, @fecha, @latitud, @longitud, @userAgent, @dispositivoNombre, @tipo, 'S', @fechaConexion)";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@numero", SqlDbType.Int).Value = ultimoId + 1;
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc;
            cmd.Parameters.Add("@compania", SqlDbType.Int).Value = numeroCompania;
            cmd.Parameters.Add("@fecha", SqlDbType.VarChar, 30).Value = FormatearFechaHora(entradaChecada);
            cmd.Parameters.Add("@latitud", SqlDbType.Decimal).Value = latitud;
            cmd.Parameters.Add("@longitud", SqlDbType.Decimal).Value = longitud;
            cmd.Parameters.Add("@userAgent", SqlDbType.VarChar, 500).Value = userAgent ?? string.Empty;
            cmd.Parameters.Add("@dispositivoNombre", SqlDbType.VarChar, 150).Value = dispositivoNombre ?? string.Empty;
            cmd.Parameters.Add("@tipo", SqlDbType.VarChar, 20).Value = tipoMovimiento.ToUpperInvariant();
            cmd.Parameters.Add("@fechaConexion", SqlDbType.VarChar, 30).Value = FormatearFechaHora(DateTime.Now);
            var rows = await cmd.ExecuteNonQueryAsync();
            if (rows > 0) await InsertarKardexAsync(tipoMovimiento, conn, numeroCompania, numeroEmpleado, "X");
            return rows > 0;
        }

        public async Task<string> EnviarSolicitudAsync(SolicitudCreacionDto dto)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            await conn.OpenAsync();
            int ultimoId = await ObtenerIdMax(conn, "AMN_Solicitudes");
            int nuevoNumero = ultimoId + 1;
            string fechaActual = FormatearFechaHora(DateTime.Now);
            string fechaExpiracion = FormatearFechaHora(DateTime.Now.AddDays(1));
            const string query = @"INSERT INTO AMN_Solicitudes (Numero, RFC, Numero_Compañia, Motivo, Fecha_Solicitud, Fecha_Accion, Fecha_Expiracion, Estado_Solicitud, Tipo_Dispositivo) VALUES (@numero, @rfc, @compania, @motivo, @fechaSolicitud, @fechaAccion, @fechaExpiracion, @estado, @tipoDispositivo)";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@numero", SqlDbType.Int).Value = nuevoNumero;
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = dto.Rfc.Trim().ToUpperInvariant();
            cmd.Parameters.Add("@compania", SqlDbType.Int).Value = dto.NumeroCompania;
            cmd.Parameters.Add("@motivo", SqlDbType.VarChar, 150).Value = dto.Motivo.Trim();
            cmd.Parameters.Add("@fechaSolicitud", SqlDbType.VarChar, 30).Value = fechaActual;
            cmd.Parameters.Add("@fechaAccion", SqlDbType.VarChar, 30).Value = string.Empty;
            cmd.Parameters.Add("@fechaExpiracion", SqlDbType.VarChar, 30).Value = fechaExpiracion.Trim();
            cmd.Parameters.Add("@estado", SqlDbType.VarChar, 1).Value = "P";
            cmd.Parameters.Add("@tipoDispositivo", SqlDbType.VarChar, 150).Value = dto.TipoDispositivo.Trim();
            var rows = await cmd.ExecuteNonQueryAsync();
            return rows > 0 ? fechaExpiracion : string.Empty;
        }

        public async Task<bool> ConsultarExistenciaSolicitud(SolicitudCreacionDto dto)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            const string query = @"SELECT COUNT(1) FROM AMN_Solicitudes WHERE RFC = @rfc AND Numero_Compañia = @compania AND Estado_Solicitud = 'P' AND Fecha_Expiracion >= @fechaActual";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = dto.Rfc.Trim().ToUpperInvariant();
            cmd.Parameters.Add("@compania", SqlDbType.Int).Value = dto.NumeroCompania;
            cmd.Parameters.Add("@fechaActual", SqlDbType.VarChar, 30).Value = FormatearFechaHora(DateTime.Now);
            await conn.OpenAsync();
            var count = (int?)await cmd.ExecuteScalarAsync() ?? 0;
            return count > 0;
        }

        public async Task<string> ObtenerUltimoMovimientoHoyAsync(string rfc)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            const string query = @"SELECT TOP 1 Tipo_Movimiento  FROM AMN_Registros_Checador WHERE RFC = @rfc AND CONVERT(date, Fecha_Hora) = CONVERT(date, GETDATE()) ORDER BY Fecha_Hora DESC";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc;
            await conn.OpenAsync();
            var result = await cmd.ExecuteScalarAsync();
            return result?.ToString()?.ToUpperInvariant() ?? string.Empty;
        }

        public async Task<HistoricoAMNResponse[]> ObtenerHistoricoAmnAsync(HistoricoAMNDto dto)
        {
            var resultado = new List<HistoricoAMNResponse>();
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            const string query = @"SELECT Numero, RFC, Numero_Compañia, Fecha_Hora, Latitud, Longitud, Dispositivo_Nombre, Tipo_Movimiento FROM AMN_Registros_Checador 
                                 WHERE RFC = @rfc AND Numero_Compañia = @compañia;";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = dto.Rfc;
            cmd.Parameters.Add("@compañia", SqlDbType.Int).Value = dto.NumeroCompania;
            await conn.OpenAsync();
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                resultado.Add(new HistoricoAMNResponse
                {
                    Numero = reader.IsDBNull(0) ? 0 : reader.GetInt32(0),
                    Rfc = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    NumeroCompania = reader.IsDBNull(2) ? 0 : reader.GetInt32(2),
                    FechaHora = reader.IsDBNull(3) ? string.Empty : reader[3].ToString() ?? string.Empty,
                    Latitud = reader.IsDBNull(4) ? 0m : reader.GetDecimal(4),
                    Longitud = reader.IsDBNull(5) ? 0m : reader.GetDecimal(5),
                    DispositivoNombre = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    TipoMovimiento = reader.IsDBNull(7) ? string.Empty : reader.GetString(7)
                });
            }

            return resultado.ToArray();
        }

        public async Task<bool> GuardarSuscripcionPushAsync(string rfc, string dispositivoNombre, string subscriptionJson)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            const string query = @"UPDATE AMN_Biometria SET Push_Subscription = @subscription WHERE RFC = @rfc AND Dispositivo_Nombre = @dispositivo AND Baja = ''";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc.Trim().ToUpperInvariant();
            cmd.Parameters.Add("@dispositivo", SqlDbType.VarChar, 150).Value = dispositivoNombre ?? string.Empty;
            cmd.Parameters.Add("@subscription", SqlDbType.NVarChar, -1).Value = subscriptionJson ?? string.Empty;
            await conn.OpenAsync();
            var rows = await cmd.ExecuteNonQueryAsync();
            return rows > 0;
        }

        public async Task<string?> ObtenerSuscripcionPushAsync(string rfc, string dispositivoNombre)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            const string query = @"SELECT ISNULL(Push_Subscription, '') 
                                   FROM AMN_Biometria 
                                   WHERE RFC = @rfc AND Dispositivo_Nombre = @dispositivo AND Baja = ''";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = (rfc ?? string.Empty).Trim().ToUpperInvariant();
            cmd.Parameters.Add("@dispositivo", SqlDbType.VarChar, 150).Value = (dispositivoNombre ?? string.Empty).Trim();
            await conn.OpenAsync();
            var res = await cmd.ExecuteScalarAsync();
            var str = res?.ToString()?.Trim();
            return string.IsNullOrWhiteSpace(str) ? null : str;
        }

        public async Task<bool> EliminarSuscripcionPushAsync(string rfc, string dispositivoNombre)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            const string query = @"UPDATE AMN_Biometria SET Push_Subscription = '' WHERE RFC = @rfc AND (ISNULL(@dispositivo, '') = '' OR Dispositivo_Nombre = @dispositivo OR Dispositivo_Nombre = '') AND Baja = ''";
            using var cmd = new SqlCommand(query, conn);
            cmd.Parameters.Add("@rfc", SqlDbType.VarChar, 13).Value = rfc.Trim().ToUpperInvariant();
            cmd.Parameters.Add("@dispositivo", SqlDbType.VarChar, 150).Value = dispositivoNombre ?? string.Empty;
            await conn.OpenAsync();
            var rows = await cmd.ExecuteNonQueryAsync();
            return rows > 0;
        }

        public async Task<List<(string Rfc, string Dispositivo, string SubscriptionJson)>> ObtenerSuscripcionesPushActivasAsync()
        {
            var list = new List<(string Rfc, string Dispositivo, string SubscriptionJson)>();
            try
            {
                using var conn = (SqlConnection)_connectionFactory.CreateConnection();
                const string query = @"SELECT RFC, Dispositivo_Nombre, Push_Subscription 
                                       FROM AMN_Biometria 
                                       WHERE ISNULL(Push_Subscription, '') != '' AND Baja = ''";
                using var cmd = new SqlCommand(query, conn);
                await conn.OpenAsync();
                using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var rfc = reader.IsDBNull(0) ? "" : reader.GetString(0);
                    var disp = reader.IsDBNull(1) ? "" : reader.GetString(1);
                    var sub = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    if (!string.IsNullOrWhiteSpace(rfc) && !string.IsNullOrWhiteSpace(sub))
                    {
                        list.Add((rfc, disp, sub));
                    }
                }
            }
            catch
            {
            }
            return list;
        }

        public async Task<PasskeyCredencialDto?> ObtenerCredencialPasskeyPorIdAsync(IEnumerable<string> credentialIds)
        {
            var listaIds = credentialIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (listaIds.Length == 0)
            {
                return null;
            }

            using var conn = _connectionFactory.CreateConnection();
            const string query = @"SELECT TOP 1
                b.Numero,
                RTRIM(b.RFC) AS Rfc,
                b.Credential_Id AS CredentialId,
                b.Public_Key AS PublicKey,
                b.Sign_Count AS SignCount,
                ISNULL(b.Dispositivo_Nombre, '') AS DispositivoNombre,
                ISNULL(a.Compañia, 0) AS NumeroCompania,
                ISNULL(TRY_CAST(a.M103 AS INT), 0) AS NumeroEmpleado,
                RTRIM(ISNULL(a.M104, '')) AS Nombre
            FROM AMN_Biometria b
            INNER JOIN AMN a ON a.M105 = b.RFC AND a.M130 = ''
            WHERE b.Credential_Id IN @CredentialIds AND b.Baja = ''";

            return await conn.QueryFirstOrDefaultAsync<PasskeyCredencialDto>(query, new { CredentialIds = listaIds });
        }

        public async Task ActualizarSignCountPasskeyAsync(int numero, long signCount)
        {
            using var conn = _connectionFactory.CreateConnection();
            const string query = @"UPDATE AMN_Biometria SET Sign_Count = @SignCount WHERE Numero = @Numero";
            await conn.ExecuteAsync(query, new { Numero = numero, SignCount = signCount });
        }

        public async Task<string> ObtenerUltimoMovimientoDiaAsync(string rfc, string fechaHoy)
        {
            using var conn = _connectionFactory.CreateConnection();
            const string query = @"SELECT TOP 1 UPPER(RTRIM(Tipo_Movimiento))
            FROM AMN_Registros_Checador
            WHERE RFC = @Rfc AND LEFT(Fecha_Hora, 10) = @FechaHoy
            ORDER BY Fecha_Hora DESC, Numero DESC";

            var resultado = await conn.QueryFirstOrDefaultAsync<string?>(query, new { Rfc = rfc, FechaHoy = fechaHoy });
            return resultado?.Trim().ToUpperInvariant() ?? string.Empty;
        }

        public async Task<(bool Insertado, int Numero, string FechaHora)> InsertarChecadaChecadorFisicoAsync(
            string rfc,
            decimal latitud,
            decimal longitud,
            string userAgent,
            string dispositivoNombre,
            string tipoMovimiento)
        {
            using var conn = (SqlConnection)_connectionFactory.CreateConnection();
            await conn.OpenAsync();
            using var tx = await conn.BeginTransactionAsync();

            const string queryEmpleado = @"SELECT TOP 1
                ISNULL(Compañia, 0) AS NumeroCompania,
                ISNULL(TRY_CAST(M103 AS INT), 0) AS NumeroEmpleado
            FROM AMN
            WHERE M105 = @Rfc AND M130 = ''";

            var empleado = await conn.QueryFirstOrDefaultAsync<EmpleadoCompaniaRow>(
                queryEmpleado,
                new { Rfc = rfc },
                transaction: tx
            );

            if (empleado == null)
            {
                await tx.RollbackAsync();
                return (false, 0, string.Empty);
            }

            const string queryNumero = @"SELECT ISNULL(MAX(Numero), 0) + 1 FROM AMN_Registros_Checador WITH (UPDLOCK, HOLDLOCK)";
            int siguienteNumero = await conn.ExecuteScalarAsync<int>(queryNumero, transaction: tx);

            string fechaHora = FormatearFechaHora(DateTime.Now);
            string tipoNormalizado = tipoMovimiento.Trim().ToUpperInvariant();
            string userAgentSeguro = userAgent ?? string.Empty;
            if (userAgentSeguro.Length > 500)
            {
                userAgentSeguro = userAgentSeguro[..500];
            }

            string dispositivoSeguro = dispositivoNombre ?? string.Empty;
            if (dispositivoSeguro.Length > 150)
            {
                dispositivoSeguro = dispositivoSeguro[..150];
            }

            const string queryInsert = @"INSERT INTO AMN_Registros_Checador
                (Numero, RFC, Numero_Compañia, Fecha_Hora, Dispositivo_User_Agent, Dispositivo_Nombre, Tipo_Movimiento, Firma_Valida, Latitud, Longitud, Fecha_Hora_Registro)
            VALUES
                (@Numero, @Rfc, @NumeroCompania, @FechaHora, @UserAgent, @DispositivoNombre, @TipoMovimiento, 'S', @Latitud, @Longitud, @FechaHoraRegistro)";

            int rows = await conn.ExecuteAsync(queryInsert, new
            {
                Numero = siguienteNumero,
                Rfc = rfc,
                NumeroCompania = empleado.NumeroCompania,
                FechaHora = fechaHora,
                UserAgent = userAgentSeguro,
                DispositivoNombre = dispositivoSeguro,
                TipoMovimiento = tipoNormalizado,
                Latitud = latitud,
                Longitud = longitud,
                FechaHoraRegistro = fechaHora
            }, transaction: tx);

            await tx.CommitAsync();

            if (rows > 0)
            {
                await InsertarKardexAsync(tipoNormalizado, conn, empleado.NumeroCompania, empleado.NumeroEmpleado, "X");
            }

            return (rows > 0, siguienteNumero, fechaHora);
        }

        private sealed class EmpleadoCompaniaRow
        {
            public int NumeroCompania { get; set; }
            public int NumeroEmpleado { get; set; }
        }

        public async Task<UltimoMovimientoMovilDto?> ObtenerUltimoMovimientoMovilAsync(int desdeNumero)
        {
            using var conn = _connectionFactory.CreateConnection();
            const string query = @"SELECT TOP 1
                r.Numero,
                RTRIM(r.RFC) AS Rfc,
                RTRIM(ISNULL(a.M104, '')) AS Nombre,
                r.Numero_Compañia AS NumeroCompania,
                r.Fecha_Hora AS FechaHora,
                ISNULL(r.Dispositivo_Nombre, '') AS DispositivoNombre,
                UPPER(RTRIM(r.Tipo_Movimiento)) AS TipoMovimiento
            FROM AMN_Registros_Checador r
            LEFT JOIN AMN a ON a.M105 = r.RFC AND a.M130 = ''
            WHERE ISNULL(r.Dispositivo_Nombre, '') <> 'Windows Device (Sensor Fisico)'
              AND r.Numero > @DesdeNumero
            ORDER BY r.Numero DESC";

            return await conn.QueryFirstOrDefaultAsync<UltimoMovimientoMovilDto>(query, new { DesdeNumero = desdeNumero });
        }
    }
}
