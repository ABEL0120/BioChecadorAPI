using System.Collections.Concurrent;
using System.Globalization;
using BioChecadorAPI.Services;
using BioChecadorAPI.DTOs;
using BioChecadorAPI.Repositories;

namespace BioChecadorAPI.BackgroundTasks
{
    public class AlertaEnvioItem
    {
        public string ServerId { get; set; } = "principal";
        public string Rfc { get; set; } = string.Empty;
        public string Titulo { get; set; } = string.Empty;
        public string Cuerpo { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public List<DispositivoPushDto> Dispositivos { get; set; } = new();
    }

    public class RecordatoriosTurnoWorker : BackgroundService
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IPushSubscriptionStore _subStore;
        private readonly IServidorConfigStore _servidorStore;
        private readonly ILogger<RecordatoriosTurnoWorker> _logger;
        private readonly ConcurrentDictionary<string, HashSet<int>> _etapasEnviadasHoy = new();
        private DateTime _fechaUltimaLimpieza = DateTime.Today;

        public RecordatoriosTurnoWorker(
            IServiceProvider serviceProvider,
            IPushSubscriptionStore subStore,
            IServidorConfigStore servidorStore,
            ILogger<RecordatoriosTurnoWorker> logger)
        {
            _serviceProvider = serviceProvider;
            _subStore = subStore;
            _servidorStore = servidorStore;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("RecordatoriosTurnoWorker iniciado.");

            // Sincronizar suscripciones persistidas en Base de Datos SQL (AMN_Biometria)
            try
            {
                await _subStore.SincronizarDesdeBDAsync(_serviceProvider, _servidorStore);
                _logger.LogInformation("Sincronización inicial de suscripciones push completada con éxito.");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Advertencia en sincronización inicial de suscripciones push.");
            }

            const int intervaloMinutos = 1;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var ahoraLocal = DateTime.Now;
                    int minutoSiguiente = (ahoraLocal.Minute / intervaloMinutos + 1) * intervaloMinutos;
                    var siguientePunto = new DateTime(
                        ahoraLocal.Year,
                        ahoraLocal.Month,
                        ahoraLocal.Day,
                        ahoraLocal.Hour,
                        0,
                        0,
                        DateTimeKind.Local
                    ).AddMinutes(minutoSiguiente).AddMilliseconds(200);

                    var tiempoEspera = siguientePunto - DateTime.Now;
                    if (tiempoEspera.TotalMilliseconds > 0)
                    {
                        await Task.Delay(tiempoEspera, stoppingToken);
                    }

                    if (DateTime.Today > _fechaUltimaLimpieza)
                    {
                        _etapasEnviadasHoy.Clear();
                        _fechaUltimaLimpieza = DateTime.Today;
                    }

                    await ProcesarRecordatoriosAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error no controlado en ciclo de RecordatoriosTurnoWorker.");
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                }
            }

            _logger.LogInformation("RecordatoriosTurnoWorker detenido.");
        }

        private async Task ProcesarRecordatoriosAsync(CancellationToken stoppingToken)
        {
            try
            {
                await _subStore.SincronizarDesdeBDAsync(_serviceProvider, _servidorStore);
            }
            catch (Exception exSync)
            {
                _logger.LogWarning(exSync, "Aviso en sincronización periódica de suscripciones push.");
            }
            var empleados = _subStore.ObtenerTodas();
            if (empleados.Count == 0) return;

            var hoy = DateTime.Today;
            var hoyStr = hoy.ToString("yyyy-MM-dd");
            var ahora = DateTime.Now.TimeOfDay;
            var diaHoyNombre = Normalizar(hoy.ToString("dddd", new CultureInfo("es-MX")));
            var principalId = _servidorStore.ObtenerPrincipalId(AmbitosServidor.Pwa);
            var activoId = _servidorStore.ObtenerActivoId(AmbitosServidor.Pwa);

            var alertasAEnviar = new List<AlertaEnvioItem>();

            foreach (var grupo in empleados
                .Where(e => string.Equals(string.IsNullOrWhiteSpace(e.ServerId) ? principalId : e.ServerId.Trim(), activoId, StringComparison.OrdinalIgnoreCase))
                .GroupBy(_ => activoId, StringComparer.OrdinalIgnoreCase))
            {
                var serverId = grupo.Key;
                using var checkScope = _serviceProvider.CreateScope();
                var srvCtx = checkScope.ServiceProvider.GetRequiredService<IServidorContextAccessor>();
                srvCtx.EstablecerServidorActual(serverId);
                var amnRepo = checkScope.ServiceProvider.GetRequiredService<IAmnRepository>();

                foreach (var emp in grupo)
                {
                    if (emp.Dispositivos == null || emp.Dispositivos.Count == 0) continue;

                    var diaConfig = emp.Dias?.FirstOrDefault(d => Normalizar(d.DiaNombre) == diaHoyNombre);
                    if (diaConfig == null || !diaConfig.EsLaborable) continue;

                    var ultimoMov = emp.UltimoMovimiento;
                    if (emp.FechaUltimoMovimiento != hoyStr || string.IsNullOrEmpty(ultimoMov))
                    {
                        try
                        {
                            var movDb = await amnRepo.ObtenerUltimoMovimientoHoyAsync(emp.Rfc);
                            if (!string.IsNullOrWhiteSpace(movDb))
                            {
                                ultimoMov = movDb;
                                emp.UltimoMovimiento = movDb;
                                emp.FechaUltimoMovimiento = hoyStr;
                            }
                            else
                            {
                                ultimoMov = null;
                            }
                        }
                        catch
                        {
                            ultimoMov = null;
                        }
                    }

                    string? proximoTipo = null;
                    string? horaEventoStr = null;
                    string titulo = "";
                    string mensaje = "";

                    if (!string.IsNullOrEmpty(ultimoMov))
                    {
                        if (ultimoMov == "ENTRADA" || ultimoMov == "RETARDO")
                        {
                            if (!string.IsNullOrWhiteSpace(diaConfig.SalidaComida))
                            {
                                proximoTipo = "SALIDA_COMIDA";
                                horaEventoStr = diaConfig.SalidaComida;
                                titulo = "Recordatorio de Comida";
                                mensaje = "Tu hora de comida inicia";
                            }
                            else
                            {
                                proximoTipo = "SALIDA";
                                horaEventoStr = diaConfig.Salida;
                                titulo = "Recordatorio de Fin de Turno";
                                mensaje = "Tu turno finaliza";
                            }
                        }
                        else if (ultimoMov == "SALIDA_COMIDA")
                        {
                            proximoTipo = "ENTRADA_COMIDA";
                            horaEventoStr = diaConfig.RegresoComida;
                            titulo = "Recordatorio de Fin de Comida";
                            mensaje = "Tu tiempo de comida termina";
                        }
                        else if (ultimoMov == "ENTRADA_COMIDA")
                        {
                            proximoTipo = "SALIDA";
                            horaEventoStr = diaConfig.Salida;
                            titulo = "Recordatorio de Fin de Turno";
                            mensaje = "Tu turno finaliza";
                        }
                    }
                    else
                    {
                        // Si no ha checado entrada en el día, únicamente recordar ENTRADA (no comida/salida)
                        if (EstaPendienteOProximo(diaConfig.Entrada, ahora))
                        {
                            proximoTipo = "ENTRADA";
                            horaEventoStr = diaConfig.Entrada;
                            titulo = "Recordatorio de Entrada";
                            mensaje = "Tu turno de trabajo inicia";
                        }
                    }

                    if (string.IsNullOrEmpty(proximoTipo) || string.IsNullOrWhiteSpace(horaEventoStr)) continue;

                    if (!TryParseHora(horaEventoStr, out var horaEvento)) continue;

                    var minutosFaltantes = (horaEvento - ahora).TotalMinutes;

                    int? etapaActual = null;
                    if (minutosFaltantes <= 11.5 && minutosFaltantes >= 8.0)
                    {
                        etapaActual = 1;
                    }
                    else if (minutosFaltantes <= 4.5 && minutosFaltantes >= 1.0)
                    {
                        etapaActual = 2;
                    }

                    if (!etapaActual.HasValue) continue;

                    var claveAlerta = $"{hoy:yyyyMMdd}_{serverId}_{emp.Rfc}_{proximoTipo}";

                    var etapas = _etapasEnviadasHoy.GetOrAdd(claveAlerta, _ => new HashSet<int>());
                    lock (etapas)
                    {
                        if (etapas.Contains(etapaActual.Value)) continue;
                        etapas.Add(etapaActual.Value);
                    }

                    int minAprox = (int)Math.Ceiling(minutosFaltantes);
                    string textoMin = minAprox <= 1 ? "en 1 minuto" : $"en {minAprox} minutos";
                    string cuerpo = $"{mensaje} {textoMin} (a las {horaEventoStr}). Recuerda checar tu asistencia.";
                    string tagAlerta = $"reloj-{proximoTipo.ToLowerInvariant()}-{etapaActual.Value}";

                    alertasAEnviar.Add(new AlertaEnvioItem
                    {
                        ServerId = serverId,
                        Rfc = emp.Rfc,
                        Titulo = titulo,
                        Cuerpo = cuerpo,
                        Tag = tagAlerta,
                        Dispositivos = emp.Dispositivos.ToList()
                    });
                }
            }

            if (alertasAEnviar.Count == 0) return;

            using var sendScope = _serviceProvider.CreateScope();
            var pushService = sendScope.ServiceProvider.GetRequiredService<IPushNotificationService>();
            var dispositivosExpirados = new ConcurrentBag<(string ServerId, string Rfc, string Dispositivo)>();

            await Parallel.ForEachAsync(alertasAEnviar, new ParallelOptions
            {
                MaxDegreeOfParallelism = 15,
                CancellationToken = stoppingToken
            }, async (alerta, ct) =>
            {
                foreach (var disp in alerta.Dispositivos)
                {
                    try
                    {
                        // 10 segundos de timeout para evitar sockets colgados pero dando margen a celulares
                        using var ctsTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, ctsTimeout.Token);

                        var res = await pushService.EnviarNotificacionAsync(
                            disp.PushSubscription,
                            alerta.Titulo,
                            alerta.Cuerpo,
                            url: "/home",
                            tag: alerta.Tag,
                            ct: linkedCts.Token
                        );

                        if (res == PushEnvioResultado.SuscripcionExpirada)
                        {
                            dispositivosExpirados.Add((alerta.ServerId, alerta.Rfc, disp.Dispositivo));
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error al disparar push a RFC {Rfc} - Dispositivo {Dispositivo}", alerta.Rfc, disp.Dispositivo);
                    }
                }
            });

            // ÚNICAMENTE se eliminan dispositivos si el servidor push (FCM) confirmó 410 Gone / 404 NotFound
            if (!dispositivosExpirados.IsEmpty)
            {
                foreach (var grupoExp in dispositivosExpirados.GroupBy(x => x.ServerId, StringComparer.OrdinalIgnoreCase))
                {
                    using var remScope = _serviceProvider.CreateScope();
                    var srvCtx = remScope.ServiceProvider.GetRequiredService<IServidorContextAccessor>();
                    srvCtx.EstablecerServidorActual(grupoExp.Key);
                    var amnRepoRem = remScope.ServiceProvider.GetRequiredService<IAmnRepository>();

                    foreach (var (srvId, rfc, disp) in grupoExp)
                    {
                        _logger.LogInformation("Eliminando dispositivo expirado/inválido: RFC {Rfc} ({ServerId}) - {Dispositivo}", rfc, srvId, disp);
                        await _subStore.EliminarDispositivoAsync(rfc, disp, srvId);
                        await amnRepoRem.EliminarSuscripcionPushAsync(rfc, disp);
                    }
                }
            }
        }

        private static bool EstaPendienteOProximo(string? horaStr, TimeSpan ahora)
        {
            if (string.IsNullOrWhiteSpace(horaStr)) return false;
            if (!TryParseHora(horaStr, out var hora)) return false;
            return (hora - ahora).TotalMinutes >= -5;
        }

        private static bool TryParseHora(string str, out TimeSpan ts)
        {
            if (TimeSpan.TryParse(str, out ts)) return true;
            if (DateTime.TryParse(str, out var dt))
            {
                ts = dt.TimeOfDay;
                return true;
            }
            ts = default;
            return false;
        }

        private static string Normalizar(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            return s.Normalize(System.Text.NormalizationForm.FormD)
                    .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    .Aggregate("", (current, c) => current + c)
                    .ToLowerInvariant()
                    .Trim();
        }
    }
}
