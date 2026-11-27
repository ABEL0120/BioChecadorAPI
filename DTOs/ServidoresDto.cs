using System.ComponentModel.DataAnnotations;

namespace BioChecadorAPI.DTOs
{
    public static class AmbitosServidor
    {
        public const string Pwa = "pwa";
        public const string Escritorio = "escritorio";

        public static string Normalizar(string? ambito)
        {
            if (string.IsNullOrWhiteSpace(ambito)) return Pwa;
            var val = ambito.Trim().ToLowerInvariant();
            return val is Escritorio or "desktop" or "sensor" or "sensor-fisico"
                ? Escritorio
                : Pwa;
        }
    }

    public class ServidorAuthRequestDto
    {
        [Required(ErrorMessage = "La clave de acceso es obligatoria.")]
        public string Clave { get; set; } = string.Empty;
    }

    public class ServidorAuthResponseDto
    {
        public string AdminToken { get; set; } = string.Empty;
        public DateTime ExpiraUtc { get; set; }
        public List<ServidorResumenDto> Servidores { get; set; } = new();
    }

    public class ServidorResumenDto
    {
        public string Id { get; set; } = string.Empty;
        public string Ambito { get; set; } = AmbitosServidor.Pwa;
        public string Nombre { get; set; } = string.Empty;
        public string Host { get; set; } = string.Empty;
        public string BaseDatos { get; set; } = string.Empty;
        public string Usuario { get; set; } = string.Empty;
        public string? NominaDocApiUrl { get; set; }
        public bool TrustServerCertificate { get; set; } = true;
        public bool Encrypt { get; set; } = false;
        public bool EsPrincipal { get; set; }
        public bool EsActivo { get; set; }
        public DateTime FechaCreacionUtc { get; set; }
    }

    public class EstadoServidorPublicoDto
    {
        public string Id { get; set; } = string.Empty;
        public string Ambito { get; set; } = AmbitosServidor.Pwa;
        public string Nombre { get; set; } = string.Empty;
        public string Host { get; set; } = string.Empty;
        public string BaseDatos { get; set; } = string.Empty;
        public bool EsPrincipal { get; set; }
        public bool EsActivo { get; set; }
    }

    public class CrearServidorRequestDto
    {
        [MaxLength(20)]
        public string Ambito { get; set; } = AmbitosServidor.Pwa;

        [Required(ErrorMessage = "El nombre del servidor es obligatorio.")]
        [MaxLength(80)]
        public string Nombre { get; set; } = string.Empty;

        [Required(ErrorMessage = "El host o IP del servidor es obligatorio.")]
        [MaxLength(150)]
        public string Host { get; set; } = string.Empty;

        [Required(ErrorMessage = "El nombre de la base de datos es obligatorio.")]
        [MaxLength(120)]
        public string BaseDatos { get; set; } = string.Empty;

        [Required(ErrorMessage = "El usuario SQL es obligatorio.")]
        [MaxLength(120)]
        public string Usuario { get; set; } = string.Empty;

        [Required(ErrorMessage = "La contraseña SQL es obligatoria.")]
        [MaxLength(200)]
        public string Password { get; set; } = string.Empty;

        public bool TrustServerCertificate { get; set; } = true;
        public bool Encrypt { get; set; } = false;

        [MaxLength(300)]
        public string? NominaDocApiUrl { get; set; }

        public bool ProbarAntesDeGuardar { get; set; } = true;
    }

    public class ActualizarServidorRequestDto
    {
        [Required(ErrorMessage = "El nombre del servidor es obligatorio.")]
        [MaxLength(80)]
        public string Nombre { get; set; } = string.Empty;

        [Required(ErrorMessage = "El host o IP del servidor es obligatorio.")]
        [MaxLength(150)]
        public string Host { get; set; } = string.Empty;

        [Required(ErrorMessage = "El nombre de la base de datos es obligatorio.")]
        [MaxLength(120)]
        public string BaseDatos { get; set; } = string.Empty;

        [Required(ErrorMessage = "El usuario SQL es obligatorio.")]
        [MaxLength(120)]
        public string Usuario { get; set; } = string.Empty;

        [MaxLength(200)]
        public string? Password { get; set; }

        public bool TrustServerCertificate { get; set; } = true;
        public bool Encrypt { get; set; } = false;

        [MaxLength(300)]
        public string? NominaDocApiUrl { get; set; }

        public bool ProbarAntesDeGuardar { get; set; } = true;
    }

    public class ProbarServidorRequestDto
    {
        public string? Id { get; set; }
        public string? Host { get; set; }
        public string? BaseDatos { get; set; }
        public string? Usuario { get; set; }
        public string? Password { get; set; }
        public bool TrustServerCertificate { get; set; } = true;
        public bool Encrypt { get; set; } = false;
    }

    public class ProbarServidorResponseDto
    {
        public bool Conectado { get; set; }
        public bool EsquemaValido { get; set; }
        public long LatenciaMs { get; set; }
        public string Mensaje { get; set; } = string.Empty;
        public string? BaseDatosDetectada { get; set; }
        public string? ServidorVersion { get; set; }
    }

    public class EstructuraTablaResultadoDto
    {
        public string Tabla { get; set; } = string.Empty;
        public string Estado { get; set; } = string.Empty;
        public string Mensaje { get; set; } = string.Empty;
    }

    public class EjecutarEstructuraResponseDto
    {
        public string ServidorId { get; set; } = string.Empty;
        public string ServidorNombre { get; set; } = string.Empty;
        public string BaseDatos { get; set; } = string.Empty;
        public List<EstructuraTablaResultadoDto> Resultados { get; set; } = new();
    }
}
