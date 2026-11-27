using BioChecadorAPI.DTOs;
using BioChecadorAPI.Services;
using Microsoft.AspNetCore.Mvc;
using static BioChecadorAPI.Helpers.ResponseHelper;

namespace BioChecadorAPI.Controllers
{
    [ApiController]
    [Route("api/servidores")]
    public class ServidoresController : ControllerBase
    {
        private const string HeaderAdminToken = "X-Admin-Token";

        private readonly IServidorConfigStore _store;
        private readonly IServidorContextAccessor _contextAccessor;
        private readonly IServidorTokenService _tokenService;
        private readonly ILogger<ServidoresController> _logger;

        public ServidoresController(
            IServidorConfigStore store,
            IServidorContextAccessor contextAccessor,
            IServidorTokenService tokenService,
            ILogger<ServidoresController> logger)
        {
            _store = store;
            _contextAccessor = contextAccessor;
            _tokenService = tokenService;
            _logger = logger;
        }

        [HttpPost("auth")]
        [ProducesResponseType(typeof(ApiResponse<ServidorAuthResponseDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<ServidorAuthResponseDto>), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ApiResponse<ServidorAuthResponseDto>), StatusCodes.Status429TooManyRequests)]
        public IActionResult Autorizar([FromBody] ServidorAuthRequestDto dto, [FromQuery] string? ambito = null)
        {
            if (!ModelState.IsValid)
            {
                return BadRequest(new ApiResponse<ServidorAuthResponseDto>
                {
                    Success = false,
                    Message = ObtenerErroresModelState()
                });
            }

            string clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var (permitido, reintentarEn) = _tokenService.VerificarRateLimit(clientIp);
            if (!permitido)
            {
                int minutos = Math.Max(1, (int)Math.Ceiling(reintentarEn?.TotalMinutes ?? 1));
                return StatusCode(StatusCodes.Status429TooManyRequests, new ApiResponse<ServidorAuthResponseDto>
                {
                    Success = false,
                    Message = $"Demasiados intentos fallidos. Intenta de nuevo en {minutos} minuto(s)."
                });
            }

            if (!_tokenService.ValidarClaveMaestra(dto.Clave))
            {
                _tokenService.RegistrarIntentoFallido(clientIp);
                _logger.LogWarning("Intento fallido de acceso administrativo a servidores desde IP {Ip}", clientIp);
                return Unauthorized(new ApiResponse<ServidorAuthResponseDto>
                {
                    Success = false,
                    Message = "Clave de acceso incorrecta."
                });
            }

            _tokenService.LimpiarIntentosFallidos(clientIp);
            var (adminToken, expiraUtc) = _tokenService.GenerarAdminToken();

            _logger.LogInformation("Acceso administrativo a servidores concedido para IP {Ip}", clientIp);

            string ambitoObjetivo = string.IsNullOrWhiteSpace(ambito)
                ? _contextAccessor.Ambito
                : AmbitosServidor.Normalizar(ambito);

            return Ok(new ApiResponse<ServidorAuthResponseDto>
            {
                Success = true,
                Message = "Acceso concedido.",
                Data = new ServidorAuthResponseDto
                {
                    AdminToken = adminToken,
                    ExpiraUtc = expiraUtc,
                    Servidores = _store.ListarResumen(ambitoObjetivo)
                }
            });
        }

        [HttpGet("actual")]
        [ProducesResponseType(typeof(ApiResponse<EstadoServidorPublicoDto>), StatusCodes.Status200OK)]
        public IActionResult ObtenerServidorActual([FromQuery] string? ambito = null)
        {
            string ambitoObjetivo = string.IsNullOrWhiteSpace(ambito)
                ? _contextAccessor.Ambito
                : AmbitosServidor.Normalizar(ambito);

            var actual = _store.ObtenerActivo(ambitoObjetivo);
            if (actual == null)
            {
                return NotFound(new ApiResponse<EstadoServidorPublicoDto>
                {
                    Success = false,
                    Message = "No hay servidor activo configurado."
                });
            }

            return Ok(new ApiResponse<EstadoServidorPublicoDto>
            {
                Success = true,
                Message = "Servidor activo obtenido.",
                Data = new EstadoServidorPublicoDto
                {
                    Id = actual.Id,
                    Ambito = actual.Ambito,
                    Nombre = actual.Nombre,
                    Host = actual.Host,
                    BaseDatos = actual.BaseDatos,
                    EsPrincipal = actual.EsPrincipal,
                    EsActivo = actual.EsActivo
                }
            });
        }

        [HttpGet("publicos")]
        [ProducesResponseType(typeof(ApiResponse<List<EstadoServidorPublicoDto>>), StatusCodes.Status200OK)]
        public IActionResult ListarPublicos([FromQuery] string? ambito = null)
        {
            string ambitoObjetivo = string.IsNullOrWhiteSpace(ambito)
                ? _contextAccessor.Ambito
                : AmbitosServidor.Normalizar(ambito);

            var lista = _store.ListarResumen(ambitoObjetivo)
                .Select(s => new EstadoServidorPublicoDto
                {
                    Id = s.Id,
                    Ambito = s.Ambito,
                    Nombre = s.Nombre,
                    Host = s.Host,
                    BaseDatos = s.BaseDatos,
                    EsPrincipal = s.EsPrincipal,
                    EsActivo = s.EsActivo
                })
                .ToList();

            return Ok(new ApiResponse<List<EstadoServidorPublicoDto>>
            {
                Success = true,
                Message = "Servidores públicos obtenidos.",
                Data = lista
            });
        }

        [HttpGet]
        [ProducesResponseType(typeof(ApiResponse<List<ServidorResumenDto>>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<List<ServidorResumenDto>>), StatusCodes.Status401Unauthorized)]
        public IActionResult Listar([FromQuery] string? ambito = null)
        {
            if (!ValidarAdminHeader(out var unauthorizedResult))
            {
                return unauthorizedResult!;
            }

            return Ok(new ApiResponse<List<ServidorResumenDto>>
            {
                Success = true,
                Message = "Servidores obtenidos.",
                Data = _store.ListarResumen(ambito)
            });
        }

        [HttpPost("probar")]
        [ProducesResponseType(typeof(ApiResponse<ProbarServidorResponseDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<ProbarServidorResponseDto>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<ProbarServidorResponseDto>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Probar([FromBody] ProbarServidorRequestDto dto)
        {
            if (!ValidarAdminHeader(out var unauthorizedResult))
            {
                return unauthorizedResult!;
            }

            var resultado = await _store.ProbarConexionAsync(dto);
            if (!resultado.Conectado || !resultado.EsquemaValido)
            {
                return BadRequest(new ApiResponse<ProbarServidorResponseDto>
                {
                    Success = false,
                    Message = resultado.Mensaje,
                    Data = resultado
                });
            }

            return Ok(new ApiResponse<ProbarServidorResponseDto>
            {
                Success = true,
                Message = resultado.Mensaje,
                Data = resultado
            });
        }

        [HttpPost]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Crear([FromBody] CrearServidorRequestDto dto)
        {
            if (!ValidarAdminHeader(out var unauthorizedResult))
            {
                return unauthorizedResult!;
            }

            if (!ModelState.IsValid)
            {
                return BadRequest(new ApiResponse<ServidorResumenDto>
                {
                    Success = false,
                    Message = ObtenerErroresModelState()
                });
            }

            var (success, message, servidor) = await _store.CrearAsync(dto);
            if (!success)
            {
                return BadRequest(new ApiResponse<ServidorResumenDto>
                {
                    Success = false,
                    Message = message
                });
            }

            _logger.LogInformation("Servidor '{Nombre}' ({Id}, ámbito {Ambito}) dado de alta desde IP {Ip}",
                servidor?.Nombre, servidor?.Id, servidor?.Ambito, HttpContext.Connection.RemoteIpAddress?.ToString());

            return Ok(new ApiResponse<ServidorResumenDto>
            {
                Success = true,
                Message = message,
                Data = servidor
            });
        }

        [HttpPut("{id}")]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Actualizar(string id, [FromBody] ActualizarServidorRequestDto dto)
        {
            if (!ValidarAdminHeader(out var unauthorizedResult))
            {
                return unauthorizedResult!;
            }

            if (!ModelState.IsValid)
            {
                return BadRequest(new ApiResponse<ServidorResumenDto>
                {
                    Success = false,
                    Message = ObtenerErroresModelState()
                });
            }

            var (success, message, servidor) = await _store.ActualizarAsync(id, dto);
            if (!success)
            {
                return BadRequest(new ApiResponse<ServidorResumenDto>
                {
                    Success = false,
                    Message = message
                });
            }

            _logger.LogInformation("Servidor '{Id}' actualizado desde IP {Ip}",
                id, HttpContext.Connection.RemoteIpAddress?.ToString());

            return Ok(new ApiResponse<ServidorResumenDto>
            {
                Success = true,
                Message = message,
                Data = servidor
            });
        }

        [HttpPost("{id}/activar")]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<ServidorResumenDto>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Activar(string id, [FromQuery] string? ambito = null)
        {
            if (!ValidarAdminHeader(out var unauthorizedResult))
            {
                return unauthorizedResult!;
            }

            var (success, message, servidor) = await _store.ActivarAsync(id, ambito);
            if (!success)
            {
                return BadRequest(new ApiResponse<ServidorResumenDto>
                {
                    Success = false,
                    Message = message
                });
            }

            _logger.LogInformation("Servidor activo ({Ambito}) cambiado a '{Nombre}' ({Id}) desde IP {Ip}",
                servidor?.Ambito, servidor?.Nombre, servidor?.Id, HttpContext.Connection.RemoteIpAddress?.ToString());

            return Ok(new ApiResponse<ServidorResumenDto>
            {
                Success = true,
                Message = message,
                Data = servidor
            });
        }

        [HttpDelete("{id}")]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
        public async Task<IActionResult> Eliminar(string id)
        {
            if (!ValidarAdminHeader(out var unauthorizedResult))
            {
                return unauthorizedResult!;
            }

            var (success, message) = await _store.EliminarAsync(id);
            if (!success)
            {
                return BadRequest(new ApiResponse<object>
                {
                    Success = false,
                    Message = message
                });
            }

            _logger.LogInformation("Servidor '{Id}' eliminado desde IP {Ip}",
                id, HttpContext.Connection.RemoteIpAddress?.ToString());

            return Ok(new ApiResponse<object>
            {
                Success = true,
                Message = message
            });
        }

        [HttpPost("{id}/estructura")]
        public async Task<IActionResult> EjecutarEstructura(string id)
        {
            if (!ValidarAdminHeader(out var unauthorizedResult))
                return unauthorizedResult!;

            var (success, message, data) = await _store.EjecutarEstructuraAsync(id);
            if (!success)
            {
                return BadRequest(new ApiResponse<EjecutarEstructuraResponseDto>
                {
                    Success = false,
                    Message = message,
                    Data = data
                });
            }

            _logger.LogInformation("Estructura ejecutada en servidor {Nombre} ({BaseDatos})", data?.ServidorNombre, data?.BaseDatos);
            return Ok(new ApiResponse<EjecutarEstructuraResponseDto>
            {
                Success = true,
                Message = message,
                Data = data
            });
        }

        private bool ValidarAdminHeader(out IActionResult? unauthorizedResult)
        {
            string? token = Request.Headers[HeaderAdminToken].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(token))
            {
                token = Request.Headers.Authorization.FirstOrDefault();
            }

            if (!_tokenService.ValidarAdminToken(token))
            {
                unauthorizedResult = Unauthorized(new ApiResponse<object>
                {
                    Success = false,
                    Message = "Sesión de administración expirada o no autorizada."
                });
                return false;
            }

            unauthorizedResult = null;
            return true;
        }

        private string ObtenerErroresModelState()
        {
            return string.Join(" | ", ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => !string.IsNullOrWhiteSpace(e.ErrorMessage) ? e.ErrorMessage : e.Exception?.Message));
        }
    }
}
