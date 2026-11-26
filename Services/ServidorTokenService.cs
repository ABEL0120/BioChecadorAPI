using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace BioChecadorAPI.Services
{
    public interface IServidorTokenService
    {
        (bool Permitido, TimeSpan? ReintentarEn) VerificarRateLimit(string clienteIp);
        void RegistrarIntentoFallido(string clienteIp);
        void LimpiarIntentosFallidos(string clienteIp);
        bool ValidarClaveMaestra(string claveIngresada);
        (string Token, DateTime ExpiraUtc) GenerarAdminToken();
        bool ValidarAdminToken(string? token);
    }

    public class ServidorTokenService : IServidorTokenService
    {
        private const int MaxIntentosFallidos = 5;
        private static readonly TimeSpan VentanaIntentos = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan DuracionBloqueo = TimeSpan.FromMinutes(5);

        private sealed class IntentoEstado
        {
            public int Fallos { get; set; }
            public DateTime PrimerFalloUtc { get; set; }
            public DateTime? BloqueadoHastaUtc { get; set; }
        }

        private sealed class TokenPayload
        {
            public string Typ { get; set; } = string.Empty;
            public string Sid { get; set; } = string.Empty;
            public long Exp { get; set; }
            public string Jti { get; set; } = string.Empty;
        }

        private readonly IConfiguration _configuration;
        private readonly byte[] _hmacSecret;
        private readonly ConcurrentDictionary<string, IntentoEstado> _intentosPorIp = new();

        public ServidorTokenService(IConfiguration configuration, IDataProtectionProvider dataProtectionProvider)
        {
            _configuration = configuration;
            _hmacSecret = InicializarHmacSecret(configuration, dataProtectionProvider);
        }

        private static byte[] InicializarHmacSecret(IConfiguration configuration, IDataProtectionProvider dataProtectionProvider)
        {
            string? secretConfig = configuration["ServidoresAdmin:TokenSecret"];
            if (!string.IsNullOrWhiteSpace(secretConfig))
            {
                return SHA256.HashData(Encoding.UTF8.GetBytes(secretConfig.Trim()));
            }

            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "BioChecadorAPI");
            Directory.CreateDirectory(appDataDir);

            string keyPath = Path.Combine(appDataDir, "servidores_hmac.key");
            IDataProtector protector = dataProtectionProvider.CreateProtector("BioChecadorAPI.Servidores.HmacSecret.v1");

            if (File.Exists(keyPath))
            {
                try
                {
                    string protegido = File.ReadAllText(keyPath, Encoding.UTF8).Trim();
                    string base64 = protector.Unprotect(protegido);
                    byte[] bytes = Convert.FromBase64String(base64);
                    if (bytes.Length >= 32)
                    {
                        return bytes;
                    }
                }
                catch
                {
                }
            }

            byte[] nuevaClave = RandomNumberGenerator.GetBytes(32);
            string nuevaProtegida = protector.Protect(Convert.ToBase64String(nuevaClave));
            File.WriteAllText(keyPath, nuevaProtegida, Encoding.UTF8);
            return nuevaClave;
        }

        public (bool Permitido, TimeSpan? ReintentarEn) VerificarRateLimit(string clienteIp)
        {
            string ipKey = string.IsNullOrWhiteSpace(clienteIp) ? "unknown" : clienteIp.Trim();
            if (!_intentosPorIp.TryGetValue(ipKey, out var estado))
            {
                return (true, null);
            }

            lock (estado)
            {
                DateTime ahora = DateTime.UtcNow;
                if (estado.BloqueadoHastaUtc.HasValue)
                {
                    if (estado.BloqueadoHastaUtc.Value > ahora)
                    {
                        return (false, estado.BloqueadoHastaUtc.Value - ahora);
                    }

                    estado.Fallos = 0;
                    estado.BloqueadoHastaUtc = null;
                    estado.PrimerFalloUtc = DateTime.MinValue;
                }

                return (true, null);
            }
        }

        public void RegistrarIntentoFallido(string clienteIp)
        {
            string ipKey = string.IsNullOrWhiteSpace(clienteIp) ? "unknown" : clienteIp.Trim();
            var estado = _intentosPorIp.GetOrAdd(ipKey, _ => new IntentoEstado());

            lock (estado)
            {
                DateTime ahora = DateTime.UtcNow;
                if (estado.PrimerFalloUtc == DateTime.MinValue || (ahora - estado.PrimerFalloUtc) > VentanaIntentos)
                {
                    estado.PrimerFalloUtc = ahora;
                    estado.Fallos = 1;
                    estado.BloqueadoHastaUtc = null;
                    return;
                }

                estado.Fallos++;
                if (estado.Fallos >= MaxIntentosFallidos)
                {
                    estado.BloqueadoHastaUtc = ahora.Add(DuracionBloqueo);
                }
            }
        }

        public void LimpiarIntentosFallidos(string clienteIp)
        {
            string ipKey = string.IsNullOrWhiteSpace(clienteIp) ? "unknown" : clienteIp.Trim();
            _intentosPorIp.TryRemove(ipKey, out _);
        }

        public bool ValidarClaveMaestra(string claveIngresada)
        {
            if (string.IsNullOrWhiteSpace(claveIngresada))
            {
                return false;
            }

            string? claveHashConfig = _configuration["ServidoresAdmin:ClaveMaestraSha256"];
            if (!string.IsNullOrWhiteSpace(claveHashConfig))
            {
                byte[] hashIngresado = SHA256.HashData(Encoding.UTF8.GetBytes(claveIngresada.Trim()));
                string hexIngresado = Convert.ToHexString(hashIngresado).ToLowerInvariant();
                byte[] a = Encoding.UTF8.GetBytes(hexIngresado);
                byte[] b = Encoding.UTF8.GetBytes(claveHashConfig.Trim().ToLowerInvariant());
                return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
            }

            string? claveConfig = _configuration["ServidoresAdmin:ClaveMaestra"];
            if (string.IsNullOrWhiteSpace(claveConfig))
            {
                claveConfig = _configuration["ChecadorFisicoSecretKey"];
            }

            if (string.IsNullOrWhiteSpace(claveConfig))
            {
                return false;
            }

            byte[] hashA = SHA256.HashData(Encoding.UTF8.GetBytes(claveIngresada.Trim().ToUpperInvariant()));
            byte[] hashB = SHA256.HashData(Encoding.UTF8.GetBytes(claveConfig.Trim().ToUpperInvariant()));
            return CryptographicOperations.FixedTimeEquals(hashA, hashB);
        }

        public (string Token, DateTime ExpiraUtc) GenerarAdminToken()
        {
            int minutos = int.TryParse(_configuration["ServidoresAdmin:AdminTokenMinutos"], out int cfgMin) && cfgMin >= 1 && cfgMin <= 240
                ? cfgMin
                : 15;
            DateTime expiraUtc = DateTime.UtcNow.AddMinutes(minutos);
            string token = FirmarToken(new TokenPayload
            {
                Typ = "admin",
                Sid = "admin",
                Exp = new DateTimeOffset(expiraUtc).ToUnixTimeSeconds(),
                Jti = Guid.NewGuid().ToString("N")
            });
            return (token, expiraUtc);
        }

        public bool ValidarAdminToken(string? token)
        {
            if (!ValidarTokenInterno(token, out var payload))
            {
                return false;
            }
            return string.Equals(payload.Typ, "admin", StringComparison.Ordinal);
        }

        private string FirmarToken(TokenPayload payload)
        {
            string json = JsonSerializer.Serialize(payload);
            string payloadBase64 = Base64UrlEncode(Encoding.UTF8.GetBytes(json));
            using var hmac = new HMACSHA256(_hmacSecret);
            byte[] firma = hmac.ComputeHash(Encoding.UTF8.GetBytes(payloadBase64));
            return $"{payloadBase64}.{Base64UrlEncode(firma)}";
        }

        private bool ValidarTokenInterno(string? token, out TokenPayload payload)
        {
            payload = new TokenPayload();
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            string limpio = token.Trim();
            if (limpio.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                limpio = limpio.Substring("Bearer ".Length).Trim();
            }

            string[] partes = limpio.Split('.');
            if (partes.Length != 2)
            {
                return false;
            }

            try
            {
                byte[] firmaRecibida = Base64UrlDecode(partes[1]);
                using var hmac = new HMACSHA256(_hmacSecret);
                byte[] firmaEsperada = hmac.ComputeHash(Encoding.UTF8.GetBytes(partes[0]));

                if (firmaRecibida.Length != firmaEsperada.Length ||
                    !CryptographicOperations.FixedTimeEquals(firmaRecibida, firmaEsperada))
                {
                    return false;
                }

                string json = Encoding.UTF8.GetString(Base64UrlDecode(partes[0]));
                var parsed = JsonSerializer.Deserialize<TokenPayload>(json);
                if (parsed == null)
                {
                    return false;
                }

                long ahoraUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (parsed.Exp <= ahoraUnix)
                {
                    return false;
                }

                payload = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static byte[] Base64UrlDecode(string input)
        {
            string normalizado = input.Replace('-', '+').Replace('_', '/');
            switch (normalizado.Length % 4)
            {
                case 2: normalizado += "=="; break;
                case 3: normalizado += "="; break;
            }
            return Convert.FromBase64String(normalizado);
        }
    }
}
