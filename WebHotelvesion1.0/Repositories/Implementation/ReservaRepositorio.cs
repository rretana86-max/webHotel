using AppLogin.Data;
using Microsoft.EntityFrameworkCore;
using WebHotel_vesion1._0.Models;
using WebHotel_vesion1._0.Repositories.Interfaces;
using WebHotel_vesion1._0.ViewModel;
using WebHotel_vesion1._0.Enums;

namespace WebHotel_vesion1._0.Repositories.Implementation
{
    public class ReservaRepositorio : IReservaRepository
    {
        private readonly AppDbContext _context;
        public ReservaRepositorio(AppDbContext context)
        {


            _context = context;
        }
        public async Task<bool> ActualizarReservacion(Reserva reserva)
        {
            var reservaExistente = await _context.Tb_Reservas
                .FirstOrDefaultAsync(r => r.Id == reserva.Id && r.Estado == EstadoReserva.Pendiente);

            if (reservaExistente == null || await _context.Pagos.AnyAsync(p => p.ReservaId == reserva.Id))
            {
                return false;
            }

            reservaExistente.FechadIngreso = reserva.FechadIngreso;
            reservaExistente.FechaSalida = reserva.FechaSalida;
            reservaExistente.HabitacionId = reserva.HabitacionId;
            reservaExistente.Total = reserva.Total;
            reservaExistente.MetodoPago = reserva.MetodoPago;

            await _context.SaveChangesAsync();
            return true;
        }

        public async Task<ReservaVM> BuscarReservacion(int id)
        {
            return await _context.Tb_Reservas
                .Where(r => r.Id == id)
                .Select(r => new ReservaVM
                {
                    Id = r.Id,
                    FechaIngreso = r.FechadIngreso,
                    FechaSalida = r.FechaSalida,
                    UsuarioId = r.UsuarioId,
                    NombreUsuario = r.Usuario.NombreCompleto,
                    EmailUsuario = r.Usuario.Correo,
                    HabitacionId = r.Habitacion.Id,
                    NombreHabitacion = r.Habitacion.Descripcion,
                    PrecioPorNoche = r.Habitacion.PrecioPorNoche,
                    Total = r.Total,
                    Estado = r.Estado
                })
                .FirstOrDefaultAsync();
        }
           // create  reservation 
        public async Task<Reserva> CrearReserva(Reserva nuevareserva)
        {
            await _context.Tb_Reservas.AddAsync(nuevareserva);
            await _context.SaveChangesAsync();
            return nuevareserva;
        }

        public Task<bool> EliminarReservacion(int id)
        {
            throw new NotImplementedException();
        }

        public async Task<bool> CancelarReservacion(int id, string usuarioId)
        {
            var reserva = await _context.Tb_Reservas.FirstOrDefaultAsync(r =>
                r.Id == id &&
                r.UsuarioId == usuarioId &&
                r.Estado == EstadoReserva.Pendiente);

            if (reserva == null)
            {
                return false;
            }

            reserva.Estado = EstadoReserva.Cancelada;
            await _context.SaveChangesAsync();
            return true;
        }

        // search a book  by id 
        public async Task<ReservaVM> GetReservaPay(int id)
        {  var reserva = await _context.Tb_Reservas.Where(r => r.Id == id).Select(r => new ReservaVM
            {
                Id = r.Id,
                FechaIngreso = r.FechadIngreso,
                FechaSalida = r.FechaSalida,
                NombreUsuario = r.Usuario.NombreCompleto,
                EmailUsuario = r.Usuario.Correo,
                HabitacionId = r.Habitacion.Id,
                NombreHabitacion = r.Habitacion.Descripcion,
                PrecioPorNoche = r.Habitacion.PrecioPorNoche,
                Total = r.Total,
                Estado= r.Estado

            }).FirstOrDefaultAsync();
            return reserva; 
        }

        //Obtiene las reservas de un  cliente especifico
        public async Task<List<ReservaVM>> GetReservas(string id)
        {
            var user_reservas = await   _context.Tb_Reservas.Where(u => u.Usuario.IdUsuario == id).Select(u=> new ReservaVM {
            Id=u.Id,
             NombreHabitacion=u.Habitacion.Descripcion,
             NombreUsuario=u.Usuario.NombreCompleto,
             EmailUsuario=u.Usuario.Correo,
             PrecioPorNoche=u.Habitacion.PrecioPorNoche,
             
               FechaIngreso=u.FechadIngreso,
               FechaSalida=u.FechaSalida,
               Total=u.Total,
               Estado= u.Estado,
               CantidadNoches=(u.FechaSalida-u.FechadIngreso).Days,
               EstaPagada=_context.Pagos.Any(p => p.ReservaId == u.Id && p.Estado == EstadoPago.Pagado)

              }).ToListAsync();
           return  user_reservas;
        }

        public async Task<bool> MarcarReservaComoConfirmada(int reservaId)
        {
            var reserva = await _context.Tb_Reservas
                .FirstOrDefaultAsync(r => r.Id == reservaId && r.Estado == EstadoReserva.Pendiente);

            if (reserva == null)
            {
                return false;
            }

            reserva.Estado = EstadoReserva.Confirmada;

            await _context.SaveChangesAsync();

            return true;
        }
    }
}
