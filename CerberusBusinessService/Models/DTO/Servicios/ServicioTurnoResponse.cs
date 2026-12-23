namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioTurnoResponse
    {
        public long ServicioTurnoId { get; set; }

        public int ServicioId { get; set; }

        public int? ServicioPuestoId { get; set; }

        public string NombreTurno { get; set; } = string.Empty;

        public byte DiaSemana { get; set; }

        public TimeSpan HoraEntrada { get; set; }

        public TimeSpan HoraSalida { get; set; }

        public bool CruzaDia { get; set; }

        public bool Es24Horas { get; set; }

        public int DuracionMinutos { get; set; }

        public int DescansoMinutos { get; set; }

        public int CantidadGuardias { get; set; }

        public DateTime FechaInicioVigencia { get; set; }

        public DateTime? FechaFinVigencia { get; set; }

        public bool Estatus { get; set; }

        public DateTime FechaAlta { get; set; }

        public string UsuarioAlta { get; set; } = string.Empty;

        public DateTime? FechaModificacion { get; set; }

        public string? UsuarioModificacion { get; set; }
    }
}