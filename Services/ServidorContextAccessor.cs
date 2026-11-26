namespace BioChecadorAPI.Services
{
    public interface IServidorContextAccessor
    {
        string ServerId { get; }
        void EstablecerServidorActual(string serverId);
        string ObtenerConnectionString();
        string ObtenerNominaDocApiUrl();
    }

    public class ServidorContextAccessor : IServidorContextAccessor
    {
        private readonly IServidorConfigStore _store;
        private string _serverId;

        public ServidorContextAccessor(IServidorConfigStore store)
        {
            _store = store;
            _serverId = _store.ObtenerActivoId();
        }

        public string ServerId => _serverId;

        public void EstablecerServidorActual(string serverId)
        {
            if (!string.IsNullOrWhiteSpace(serverId) && _store.ExisteServidor(serverId))
            {
                _serverId = serverId.Trim();
            }
        }

        public string ObtenerConnectionString()
        {
            return _store.ConstruirConnectionString(_serverId);
        }

        public string ObtenerNominaDocApiUrl()
        {
            return _store.ObtenerNominaDocApiUrl(_serverId);
        }
    }
}
