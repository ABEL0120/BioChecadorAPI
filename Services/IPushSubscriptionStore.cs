using System.Text.Json;
using BioChecadorAPI.DTOs;
using BioChecadorAPI.Repositories;

namespace BioChecadorAPI.Services
{
    public interface IPushSubscriptionStore
    {
        List<EmpleadoSuscripcionPersistenteDto> ObtenerTodas();
        Task AgregarOSuscribirDispositivoAsync(string rfc, int minutosAnticipacion, List<HorarioDiaDto> dias, string dispositivo, string pushSubscription, string? ultimoMovimiento = null, string serverId = "principal");
        Task EliminarDispositivoAsync(string rfc, string dispositivo, string? serverId = null);
        void RegistrarMovimiento(string rfc, string tipoMovimiento, string? serverId = null);
        Task RegistrarMovimientoAsync(string rfc, string tipoMovimiento, string? serverId = null);
        Task SincronizarDesdeBDAsync(IServiceProvider serviceProvider, IServidorConfigStore servidorStore);
        Task SincronizarDesdeBDAsync(IAmnRepository amnRepo, IChecadorService checadorService);
    }

    public class PushSubscriptionStore : IPushSubscriptionStore
    {
        private readonly string _rutaArchivo;
        private readonly SemaphoreSlim _lock = new(1, 1);
        private List<EmpleadoSuscripcionPersistenteDto> _cache = new();
        private DateTime _ultimaFechaModificacionArchivo = DateTime.MinValue;

        public PushSubscriptionStore()
        {
            var appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BioChecadorAPI");
            if (!Directory.Exists(appDataDir))
            {
                Directory.CreateDirectory(appDataDir);
            }
            _rutaArchivo = Path.Combine(appDataDir, "suscripciones_push.json");
            var rutaAntigua = Path.Combine(AppContext.BaseDirectory, "suscripciones_push.json");
            if (!File.Exists(_rutaArchivo) && File.Exists(rutaAntigua))
            {
                try
                {
                    File.Copy(rutaAntigua, _rutaArchivo, true);
                }
                catch { }
            }
            CargarArchivo();
        }

        private void CargarArchivo()
        {
            try
            {
                if (File.Exists(_rutaArchivo))
                {
                    var json = File.ReadAllText(_rutaArchivo);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        _cache = JsonSerializer.Deserialize<List<EmpleadoSuscripcionPersistenteDto>>(json) ?? new();
                        _ultimaFechaModificacionArchivo = File.GetLastWriteTimeUtc(_rutaArchivo);
                    }
                }
            }
            catch
            {
                _cache = new();
            }
        }

        private void CargarArchivoSiCambio()
        {
            try
            {
                if (File.Exists(_rutaArchivo))
                {
                    var ultimaMod = File.GetLastWriteTimeUtc(_rutaArchivo);
                    if (ultimaMod != _ultimaFechaModificacionArchivo)
                    {
                        var json = File.ReadAllText(_rutaArchivo);
                        if (!string.IsNullOrWhiteSpace(json))
                        {
                            _cache = JsonSerializer.Deserialize<List<EmpleadoSuscripcionPersistenteDto>>(json) ?? new();
                        }
                        else
                        {
                            _cache = new();
                        }
                        _ultimaFechaModificacionArchivo = ultimaMod;
                    }
                }
                else
                {
                    _cache = new();
                    _ultimaFechaModificacionArchivo = DateTime.MinValue;
                }
            }
            catch
            {
                _cache = new();
            }
        }

        private void GuardarArchivo()
        {
            try
            {
                var opciones = new JsonSerializerOptions { WriteIndented = true };
                var json = JsonSerializer.Serialize(_cache, opciones);
                File.WriteAllText(_rutaArchivo, json);
                _ultimaFechaModificacionArchivo = File.GetLastWriteTimeUtc(_rutaArchivo);
            }
            catch
            {
            }
        }

        public List<EmpleadoSuscripcionPersistenteDto> ObtenerTodas()
        {
            lock (_cache)
            {
                CargarArchivoSiCambio();
                return _cache.Select(e => new EmpleadoSuscripcionPersistenteDto
                {
                    Rfc = e.Rfc,
                    ServerId = e.ServerId,
                    MinutosAnticipacion = e.MinutosAnticipacion,
                    UltimoMovimiento = e.UltimoMovimiento,
                    FechaUltimoMovimiento = e.FechaUltimoMovimiento,
                    Dias = e.Dias != null ? new List<HorarioDiaDto>(e.Dias) : new List<HorarioDiaDto>(),
                    Dispositivos = e.Dispositivos != null ? e.Dispositivos.Select(d => new DispositivoPushDto
                    {
                        Dispositivo = d.Dispositivo,
                        PushSubscription = d.PushSubscription
                    }).ToList() : new List<DispositivoPushDto>()
                }).ToList();
            }
        }

        public async Task AgregarOSuscribirDispositivoAsync(
            string rfc,
            int minutosAnticipacion,
            List<HorarioDiaDto> dias,
            string dispositivo,
            string pushSubscription,
            string? ultimoMovimiento = null,
            string serverId = "principal")
        {
            await _lock.WaitAsync();
            try
            {
                var rfcNorm = (rfc ?? string.Empty).Trim().ToUpperInvariant();
                var serverNorm = string.IsNullOrWhiteSpace(serverId) ? "principal" : serverId.Trim();
                var emp = _cache.FirstOrDefault(e =>
                              e.Rfc.Trim().ToUpperInvariant() == rfcNorm &&
                              string.Equals((e.ServerId ?? string.Empty).Trim(), serverNorm, StringComparison.OrdinalIgnoreCase))
                          ?? _cache.FirstOrDefault(e =>
                              e.Rfc.Trim().ToUpperInvariant() == rfcNorm &&
                              string.IsNullOrWhiteSpace(e.ServerId));

                if (emp == null)
                {
                    emp = new EmpleadoSuscripcionPersistenteDto
                    {
                        Rfc = rfcNorm,
                        ServerId = serverNorm,
                        MinutosAnticipacion = minutosAnticipacion > 0 ? minutosAnticipacion : 15,
                        Dias = dias ?? new List<HorarioDiaDto>(),
                        Dispositivos = new List<DispositivoPushDto>(),
                        UltimoMovimiento = !string.IsNullOrWhiteSpace(ultimoMovimiento) ? ultimoMovimiento.Trim().ToUpperInvariant() : null,
                        FechaUltimoMovimiento = !string.IsNullOrWhiteSpace(ultimoMovimiento) ? DateTime.Today.ToString("yyyy-MM-dd") : null
                    };
                    _cache.Add(emp);
                }
                else
                {
                    emp.ServerId = serverNorm;
                    emp.MinutosAnticipacion = minutosAnticipacion > 0 ? minutosAnticipacion : 15;
                    if (dias != null && dias.Count > 0)
                    {
                        emp.Dias = dias;
                    }
                    if (!string.IsNullOrWhiteSpace(ultimoMovimiento))
                    {
                        emp.UltimoMovimiento = ultimoMovimiento.Trim().ToUpperInvariant();
                        emp.FechaUltimoMovimiento = DateTime.Today.ToString("yyyy-MM-dd");
                    }
                }
                var dispNombre = (dispositivo ?? string.Empty).Trim();
                var dispExistente = emp.Dispositivos.FirstOrDefault(d => string.Equals(d.Dispositivo.Trim(), dispNombre, StringComparison.OrdinalIgnoreCase));
                if (dispExistente == null)
                {
                    emp.Dispositivos.Add(new DispositivoPushDto
                    {
                        Dispositivo = dispNombre,
                        PushSubscription = pushSubscription
                    });
                }
                else
                {
                    dispExistente.PushSubscription = pushSubscription;
                }
                GuardarArchivo();
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task EliminarDispositivoAsync(string rfc, string dispositivo, string? serverId = null)
        {
            await _lock.WaitAsync();
            try
            {
                var rfcNorm = (rfc ?? string.Empty).Trim().ToUpperInvariant();
                var serverNorm = (serverId ?? string.Empty).Trim();
                var empleadosCoincidentes = _cache.Where(e =>
                    e.Rfc.Trim().ToUpperInvariant() == rfcNorm &&
                    (string.IsNullOrWhiteSpace(serverNorm) ||
                     string.IsNullOrWhiteSpace(e.ServerId) ||
                     string.Equals(e.ServerId.Trim(), serverNorm, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                bool huboCambios = false;
                var dispNombre = (dispositivo ?? string.Empty).Trim();
                foreach (var emp in empleadosCoincidentes)
                {
                    int removidos = emp.Dispositivos.RemoveAll(d => string.Equals(d.Dispositivo.Trim(), dispNombre, StringComparison.OrdinalIgnoreCase));
                    if (removidos > 0) huboCambios = true;
                    if (emp.Dispositivos.Count == 0)
                    {
                        _cache.Remove(emp);
                        huboCambios = true;
                    }
                }
                if (huboCambios)
                {
                    GuardarArchivo();
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        public void RegistrarMovimiento(string rfc, string tipoMovimiento, string? serverId = null)
        {
            var rfcNorm = (rfc ?? string.Empty).Trim().ToUpperInvariant();
            var serverNorm = (serverId ?? string.Empty).Trim();
            lock (_cache)
            {
                var emp = !string.IsNullOrWhiteSpace(serverNorm)
                    ? (_cache.FirstOrDefault(e => e.Rfc.Trim().ToUpperInvariant() == rfcNorm && string.Equals((e.ServerId ?? string.Empty).Trim(), serverNorm, StringComparison.OrdinalIgnoreCase))
                       ?? _cache.FirstOrDefault(e => e.Rfc.Trim().ToUpperInvariant() == rfcNorm && string.IsNullOrWhiteSpace(e.ServerId)))
                    : _cache.FirstOrDefault(e => e.Rfc.Trim().ToUpperInvariant() == rfcNorm);

                if (emp != null)
                {
                    emp.UltimoMovimiento = (tipoMovimiento ?? string.Empty).Trim().ToUpperInvariant();
                    emp.FechaUltimoMovimiento = DateTime.Today.ToString("yyyy-MM-dd");
                    GuardarArchivo();
                }
            }
        }

        public async Task RegistrarMovimientoAsync(string rfc, string tipoMovimiento, string? serverId = null)
        {
            await _lock.WaitAsync();
            try
            {
                RegistrarMovimiento(rfc, tipoMovimiento, serverId);
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task SincronizarDesdeBDAsync(IServiceProvider serviceProvider, IServidorConfigStore servidorStore)
        {
            await _lock.WaitAsync();
            try
            {
                var activoId = servidorStore.ObtenerActivoId(AmbitosServidor.Pwa);
                var principalId = servidorStore.ObtenerPrincipalId(AmbitosServidor.Pwa);
                bool huboCambios = false;

                using var serverScope = serviceProvider.CreateScope();
                var srvCtx = serverScope.ServiceProvider.GetRequiredService<IServidorContextAccessor>();
                srvCtx.EstablecerServidorActual(activoId);
                var amnRepo = serverScope.ServiceProvider.GetRequiredService<IAmnRepository>();

                var activasEnBD = await amnRepo.ObtenerSuscripcionesPushActivasAsync();

                // Migrar entradas antiguas sin ServerId si coinciden con un registro en el servidor activo
                foreach (var emp in _cache.Where(e => string.IsNullOrWhiteSpace(e.ServerId)))
                {
                    var rfcEmp = emp.Rfc.Trim().ToUpperInvariant();
                    bool coincideEnBd = emp.Dispositivos.Any(d => activasEnBD.Any(b =>
                        b.Rfc.Trim().ToUpperInvariant() == rfcEmp &&
                        string.Equals(b.Dispositivo.Trim(), d.Dispositivo.Trim(), StringComparison.OrdinalIgnoreCase)));
                    if (coincideEnBd)
                    {
                        emp.ServerId = activoId;
                        huboCambios = true;
                    }
                }

                var listaEmp = _cache
                    .Where(e => string.Equals((string.IsNullOrWhiteSpace(e.ServerId) ? principalId : e.ServerId).Trim(), activoId, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var emp in listaEmp)
                {
                    var dispList = emp.Dispositivos.ToList();
                    foreach (var d in dispList)
                    {
                        bool existeEnBd = activasEnBD.Any(b =>
                            b.Rfc.Trim().ToUpperInvariant() == emp.Rfc.Trim().ToUpperInvariant() &&
                            string.Equals(b.Dispositivo.Trim(), d.Dispositivo.Trim(), StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(b.SubscriptionJson)
                        );
                        if (!existeEnBd)
                        {
                            emp.Dispositivos.Remove(d);
                            huboCambios = true;
                        }
                    }
                    if (emp.Dispositivos.Count == 0)
                    {
                        _cache.Remove(emp);
                        huboCambios = true;
                    }
                }

                foreach (var (rfc, disp, sub) in activasEnBD)
                {
                    var rfcNorm = (rfc ?? string.Empty).Trim().ToUpperInvariant();
                    var dispNorm = (disp ?? string.Empty).Trim();
                    var emp = _cache.FirstOrDefault(e =>
                        e.Rfc.Trim().ToUpperInvariant() == rfcNorm &&
                        string.Equals((string.IsNullOrWhiteSpace(e.ServerId) ? principalId : e.ServerId).Trim(), activoId, StringComparison.OrdinalIgnoreCase));
                    var dispExistente = emp?.Dispositivos?.FirstOrDefault(d =>
                        string.Equals(d.Dispositivo.Trim(), dispNorm, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(d.PushSubscription)
                    );
                    if (dispExistente == null)
                    {
                        await amnRepo.EliminarSuscripcionPushAsync(rfcNorm, dispNorm);
                    }
                }

                if (huboCambios)
                {
                    GuardarArchivo();
                }
            }
            catch
            {
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task SincronizarDesdeBDAsync(IAmnRepository amnRepo, IChecadorService checadorService)
        {
            await _lock.WaitAsync();
            try
            {
                var activasEnBD = await amnRepo.ObtenerSuscripcionesPushActivasAsync();
                bool huboCambios = false;
                var listaEmp = _cache.ToList();
                foreach (var emp in listaEmp)
                {
                    var dispList = emp.Dispositivos.ToList();
                    foreach (var d in dispList)
                    {
                        bool existeEnBd = activasEnBD.Any(b =>
                            b.Rfc.Trim().ToUpperInvariant() == emp.Rfc.Trim().ToUpperInvariant() &&
                            string.Equals(b.Dispositivo.Trim(), d.Dispositivo.Trim(), StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(b.SubscriptionJson)
                        );
                        if (!existeEnBd)
                        {
                            emp.Dispositivos.Remove(d);
                            huboCambios = true;
                        }
                    }
                    if (emp.Dispositivos.Count == 0)
                    {
                        _cache.Remove(emp);
                        huboCambios = true;
                    }
                }
                foreach (var (rfc, disp, sub) in activasEnBD)
                {
                    var rfcNorm = (rfc ?? string.Empty).Trim().ToUpperInvariant();
                    var dispNorm = (disp ?? string.Empty).Trim();
                    var emp = _cache.FirstOrDefault(e => e.Rfc.Trim().ToUpperInvariant() == rfcNorm);
                    var dispExistente = emp?.Dispositivos?.FirstOrDefault(d =>
                        string.Equals(d.Dispositivo.Trim(), dispNorm, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(d.PushSubscription)
                    );
                    if (dispExistente == null)
                    {
                        await amnRepo.EliminarSuscripcionPushAsync(rfcNorm, dispNorm);
                    }
                }

                if (huboCambios)
                {
                    GuardarArchivo();
                }
            }
            catch
            {
            }
            finally
            {
                _lock.Release();
            }
        }
    }
}
