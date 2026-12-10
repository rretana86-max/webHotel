using AppLogin.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.SqlClient;
using Stripe;
using WebHotel_vesion1._0.ViewModel;   
using WebHotel_vesion1._0.Repositories.Interfaces;
using WebHotel_vesion1._0.Enums;
using WebHotel_vesion1._0.Models;

namespace WebHotel_vesion1._0.Controllers
{
    [Authorize]
    public class PagosController : Controller


        
    {

        private readonly ILogger<PagosController> _logger;  
        private  readonly IConfiguration _iconfiguration;
        private readonly IReservaRepository _ireserva;
        private readonly AppDbContext _context;

        public PagosController(
    IConfiguration iconfiguration,
    IReservaRepository ireserva,
    ILogger<PagosController> logger,
    AppDbContext context)
{
    _iconfiguration = iconfiguration;
    StripeConfiguration.ApiKey = _iconfiguration["Stripe:Secretkey"];
    _ireserva = ireserva;
    _logger = logger;
    _context = context;
}
        [Authorize(Roles = "Cliente")]
        public async Task<ActionResult> Pagar(int id)
        {
            var reserva = await _ireserva.BuscarReservacion(id);
            if (reserva == null)
            {
                return NotFound();
            }

            var usuarioId = User.FindFirst("IdUsuario")?.Value;
            if (string.IsNullOrWhiteSpace(usuarioId))
            {
                return Unauthorized();
            }

            if (reserva.UsuarioId != usuarioId)
            {
                return Forbid();
            }

            if (reserva.Estado != EstadoReserva.Pendiente)
            {
                return BadRequest("La reserva no está disponible para pago.");
            }

            ViewBag.StripePublicKey = _iconfiguration["Stripe:PublicKey"];
            return View(reserva);
        }
        // GET: PagosController
        [Authorize(Roles = "Cliente")]
        [HttpPost]
        public async Task<IActionResult> ProcesarPago([FromBody] PagoRequest? pagorequest)
        {
            if (pagorequest == null || pagorequest.ReservaId <= 0)
            {
                return BadRequest(new { error = "La reserva indicada no es válida." });
            }

            // 1. Usuario con sesión activa
            var userSesion = User.FindFirst("IdUsuario")?.Value;
            if (string.IsNullOrEmpty(userSesion))
                return Unauthorized();

            // 2. Buscar la reserva
            var reserva = await _ireserva.BuscarReservacion(pagorequest.ReservaId);
            if (reserva == null)
                return NotFound(new { error = "Reserva no encontrada." });

            // 3. Que la reserva sea de este usuario
            if (reserva.UsuarioId != userSesion)
                return Forbid();

            // 4. Rechazar pagos repetidos confirmados por Stripe
            var estaPagada = await _context.Pagos
                .AnyAsync(p => p.ReservaId == reserva.Id && p.Estado == EstadoPago.Pagado);

            if (estaPagada)
            {
                return BadRequest(new { error = "Esta reserva ya fue pagada." });
            }

            // 5. Que la reserva se pueda pagar (no cancelada)
            if (reserva.Estado != EstadoReserva.Pendiente)
            {
                return BadRequest(new
                {
                    error = "La reserva no está disponible para pago."
                });
            }

            try
            {
                // 5. El monto SIEMPRE lo calcula el servidor, nunca el cliente
                var options = new PaymentIntentCreateOptions
                {
                    Amount = (long)Math.Round(reserva.Total * 100m),
                    Currency = "crc",
                    AutomaticPaymentMethods = new PaymentIntentAutomaticPaymentMethodsOptions
                    {
                        Enabled = true
                    },
                    // 6. La "nota pegada al paquete": el webhook la recibe de vuelta
                    Metadata = new Dictionary<string, string>   
                {
                    ["ReservaId"] = reserva.Id.ToString(),
                    ["UsuarioId"] = userSesion
                }
                };

                // 7. Evita crear dos PaymentIntents si el usuario hace doble clic
                var requestOptions = new RequestOptions
                {
                    IdempotencyKey = $"reserva-{reserva.Id}"
                };

                var service = new PaymentIntentService();
                var intent = await service.CreateAsync(options, requestOptions);

                var pago = await _context.Pagos
                    .FirstOrDefaultAsync(p => p.StripePaymentIntentId == intent.Id);

                if (pago == null)
                {
                    pago = new Pago
                    {
                        StripePaymentIntentId = intent.Id,
                        ReservaId = reserva.Id,
                        UsuarioId = userSesion,
                        Monto = intent.Amount / 100m,
                        Moneda = intent.Currency.ToUpperInvariant(),
                        TipoPago = TipoPago.Tarjeta,
                        Estado = EstadoPago.Pendiente,
                        MetodoPago = "Tarjeta",
                        FechaCreacion = DateTime.UtcNow
                    };
                    _context.Pagos.Add(pago);
                }
                else if (pago.Estado != EstadoPago.Pagado)
                {
                    pago.Estado = EstadoPago.Pendiente;
                }

                try
                {
                    await _context.SaveChangesAsync();
                }
                catch (DbUpdateException ex) when (EsViolacionClaveUnica(ex))
                {
                    _context.ChangeTracker.Clear();

                    var pagoExistente = await _context.Pagos
                        .FirstOrDefaultAsync(p => p.StripePaymentIntentId == intent.Id);

                    if (pagoExistente == null)
                    {
                        _logger.LogError(ex,
                            "No se encontró el pago duplicado {PaymentIntentId} de la reserva {ReservaId}.",
                            intent.Id,
                            reserva.Id);
                        return StatusCode(StatusCodes.Status500InternalServerError,
                            new { error = "No se pudo registrar el pago." });
                    }

                    _logger.LogWarning(
                        "El pago {PaymentIntentId} ya estaba registrado para la reserva {ReservaId}.",
                        intent.Id,
                        reserva.Id);
                }

                // El pago solo se confirma cuando Stripe notifica el resultado por webhook.
                return Ok(new { clientSecret = intent.ClientSecret });
            }
            catch (DbUpdateException ex)
            {
                _logger.LogError(ex, "Error de base de datos al iniciar el pago de la reserva {Id}", reserva.Id);
                return StatusCode(StatusCodes.Status500InternalServerError,
                    new { error = "No se pudo iniciar el pago." });
            }
            catch (StripeException ex)
            {
                // 9. Detalle al log, mensaje genérico al cliente
                _logger.LogError(ex, "Error de Stripe en reserva {Id}", reserva.Id);
                return BadRequest(new { error = "No se pudo iniciar el pago." });
            }
        }

        // ============================================================
        // ENDPOINT 2: actualiza el pago al recibir el evento firmado de Stripe
        // ============================================================
        [AllowAnonymous]
        [IgnoreAntiforgeryToken]
        [HttpPost("api/stripe/webhook")]
        public async Task<IActionResult> Webhook()
        {
            var json = await new StreamReader(Request.Body).ReadToEndAsync();

            Event stripeEvent;
            try
            {
                stripeEvent = EventUtility.ConstructEvent(
                    json,
                    Request.Headers["Stripe-Signature"],
                    _iconfiguration["Stripe:WebhookSecret"],
                    throwOnApiVersionMismatch: false);
            }
            catch (StripeException ex)
            {
                _logger.LogWarning(ex, "Se rechazó un webhook de Stripe con firma inválida.");
                return BadRequest();
            }

            var esExitoso = stripeEvent.Type == "payment_intent.succeeded";
            var esFallido = stripeEvent.Type == "payment_intent.payment_failed" ||
                            stripeEvent.Type == "payment_intent.canceled";
            if (!esExitoso && !esFallido)
            {
                return Ok();
            }

            var pi = (PaymentIntent)stripeEvent.Data.Object;
            if (pi.Metadata == null ||
                !pi.Metadata.TryGetValue("ReservaId", out var reservaIdValue) ||
                !int.TryParse(reservaIdValue, out var reservaId) ||
                !pi.Metadata.TryGetValue("UsuarioId", out var usuarioId))
            {
                _logger.LogError("El PaymentIntent {PaymentIntentId} no contiene metadatos de reserva válidos.", pi.Id);
                return BadRequest();
            }

            var reserva = await _context.Tb_Reservas
                .FirstOrDefaultAsync(r => r.Id == reservaId);
            if (reserva == null || reserva.UsuarioId != usuarioId)
            {
                _logger.LogError(
                    "No se pudo asociar el PaymentIntent {PaymentIntentId} con la reserva {ReservaId}.",
                    pi.Id,
                    reservaId);
                return StatusCode(StatusCodes.Status500InternalServerError);
            }

            var pago = await _context.Pagos
                .FirstOrDefaultAsync(p => p.StripePaymentIntentId == pi.Id);

            if (pago == null && esFallido)
            {
                _logger.LogWarning(
                    "No existe un pago local para el PaymentIntent fallido {PaymentIntentId}.",
                    pi.Id);
                return Ok();
            }

            if (pago != null && pago.Estado == EstadoPago.Pagado)
            {
                return Ok();
            }

            if (esFallido)
            {
                pago!.Estado = EstadoPago.Fallido;
                await _context.SaveChangesAsync();
                return Ok();
            }

            var montoEsperado = (long)Math.Round(reserva.Total * 100m);
            if (pi.AmountReceived != montoEsperado || !string.Equals(pi.Currency, "crc", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError(
                    "El monto o la moneda del PaymentIntent {PaymentIntentId} no coincide con la reserva {ReservaId}.",
                    pi.Id,
                    reservaId);
                return StatusCode(StatusCodes.Status500InternalServerError);
            }

            string? marcaTarjeta = null;
            string? ultimos4 = null;
            if (!string.IsNullOrWhiteSpace(pi.LatestChargeId))
            {
                var chargeService = new ChargeService();
                var charge = await chargeService.GetAsync(
                    pi.LatestChargeId,
                    new ChargeGetOptions { Expand = new List<string> { "payment_method_details" } });
                marcaTarjeta = charge.PaymentMethodDetails?.Card?.Brand;
                ultimos4 = charge.PaymentMethodDetails?.Card?.Last4;
            }

            pago ??= new Pago
            {
                StripePaymentIntentId = pi.Id,
                ReservaId = reserva.Id,
                UsuarioId = reserva.UsuarioId,
                FechaCreacion = DateTime.UtcNow,
                TipoPago = TipoPago.Tarjeta,
                MetodoPago = "Tarjeta"
            };

            pago.Monto = pi.AmountReceived / 100m;
            pago.Moneda = pi.Currency.ToUpperInvariant();
            pago.Estado = EstadoPago.Pagado;
            pago.MarcaTarjeta = marcaTarjeta;
            pago.Ultimos4 = ultimos4;
            pago.FechaPago = DateTime.UtcNow;

            if (_context.Entry(pago).State == EntityState.Detached)
            {
                _context.Pagos.Add(pago);
            }

            if (reserva.Estado == EstadoReserva.Pendiente)
            {
                reserva.Estado = EstadoReserva.Confirmada;
            }
            else if (reserva.Estado != EstadoReserva.Confirmada)
            {
                _logger.LogError(
                    "El pago {PaymentIntentId} se completó, pero la reserva {ReservaId} ya está en estado {Estado}.",
                    pi.Id,
                    reserva.Id,
                    reserva.Estado);
            }

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (EsViolacionClaveUnica(ex))
            {
                _context.ChangeTracker.Clear();

                var pagoExistente = await _context.Pagos
                    .FirstOrDefaultAsync(p => p.StripePaymentIntentId == pi.Id);

                if (pagoExistente == null)
                {
                    _logger.LogError(ex,
                        "No se pudo recuperar el pago único {PaymentIntentId} después de la colisión.",
                        pi.Id);
                    return StatusCode(StatusCodes.Status500InternalServerError);
                }

                pagoExistente.Monto = pi.AmountReceived / 100m;
                pagoExistente.Moneda = pi.Currency.ToUpperInvariant();
                pagoExistente.Estado = EstadoPago.Pagado;
                pagoExistente.MarcaTarjeta = marcaTarjeta;
                pagoExistente.Ultimos4 = ultimos4;
                pagoExistente.FechaPago = DateTime.UtcNow;

                var reservaExistente = await _context.Tb_Reservas
                    .FirstOrDefaultAsync(r => r.Id == reservaId);

                if (reservaExistente != null && reservaExistente.Estado == EstadoReserva.Pendiente)
                {
                    reservaExistente.Estado = EstadoReserva.Confirmada;
                }

                await _context.SaveChangesAsync();
            }

            return Ok();
        }

        private static bool EsViolacionClaveUnica(DbUpdateException exception)
        {
            var current = exception.InnerException;

            while (current != null)
            {
                if (current is SqlException sqlException)
                {
                    return sqlException.Errors
                        .Cast<SqlError>()
                        .Any(error => error.Number == 2601 || error.Number == 2627);
                }

                current = current.InnerException;
            }

            return false;
        }
    }
}
