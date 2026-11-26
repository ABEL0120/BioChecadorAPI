using System.Data;
using BioChecadorAPI.Services;
using Microsoft.Data.SqlClient;

namespace BioChecadorAPI.Data
{
    public interface IDbConnectionData
    {
        IDbConnection CreateConnection();
    }

    public class DbConnectionData : IDbConnectionData
    {
        private readonly IServidorContextAccessor _servidorContext;

        public DbConnectionData(IServidorContextAccessor servidorContext)
        {
            _servidorContext = servidorContext;
        }

        public IDbConnection CreateConnection()
        {
            return new SqlConnection(_servidorContext.ObtenerConnectionString());
        }
    }
}
