using BioChecadorAPI.DTOs;

namespace BioChecadorAPI.Services
{
    public interface IServidorContextAccessor
    {
        string Ambito { get; }
        string ServerId { get; }
        void EstablecerAmbito(string ambito);
        void EstablecerServidorActual(string serverId);
        string ObtenerConnectionString();
        string ObtenerNominaDocApiUrl();
    }

    public class ServidorContextAccessor : IServidorContextAccessor
    {
        public const string HeaderClienteOrigen = "X-Cliente-Origen";

        private readonly IServidorConfigStore _store;
        private string _ambito;
        private string _serverId;

        public ServidorContextAccessor(
            IServidorConfigStore store,
            IHttpContextAccessor httpContextAccessor)
        {
            _store = store;
            _ambito = DetectarAmbitoDesdeHttp(httpContextAccessor.HttpContext);
            _serverId = _store.ObtenerActivoId(_ambito);
        }

        public string Ambito => _ambito;
        public string ServerId => _serverId;

        public void EstablecerAmbito(string ambito)
        {
            _ambito = AmbitosServidor.Normalizar(ambito);
            _serverId = _store.ObtenerActivoId(_ambito);
        }

        public void EstablecerServidorActual(string serverId)
        {
            if (!string.IsNullOrWhiteSpace(serverId) && _store.ExisteServidor(serverId))
            {
                _serverId = serverId.Trim();
            }
        }

        public string ObtenerConnectionString()
        {
            return _store.ConstruirConnectionString(_serverId, ambito: _ambito);
        }

        public string ObtenerNominaDocApiUrl()
        {
            return _store.ObtenerNominaDocApiUrl(_serverId, ambito: _ambito);
        }

        private static string DetectarAmbitoDesdeHttp(HttpContext? httpContext)
        {
            if (httpContext == null)
            {
                return AmbitosServidor.Pwa;
            }

            if (httpContext.Request.Headers.TryGetValue(HeaderClienteOrigen, out var headerValues))
            {
                var headerVal = headerValues.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(headerVal))
                {
                    return AmbitosServidor.Normalizar(headerVal);
                }
            }

            if (httpContext.Request.Path.StartsWithSegments("/api/sensor-fisico", StringComparison.OrdinalIgnoreCase))
            {
                return AmbitosServidor.Escritorio;
            }

            if (httpContext.Request.Query.TryGetValue("ambito", out var queryValues))
            {
                var qVal = queryValues.FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(qVal))
                {
                    return AmbitosServidor.Normalizar(qVal);
                }
            }

            return AmbitosServidor.Pwa;
        }
    }
}
