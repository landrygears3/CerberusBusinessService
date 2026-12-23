namespace CerberusBusinessService.Models.DTO.ServicioSupervisor
{
    public class ServicioSupervisorMovimientoDto
    {
        public long ServicioSupervisorId { get; set; }

        public int ServicioId { get; set; }

        public int SupervisorEmpleadoId { get; set; }

        public DateTime FechaInicio { get; set; }

        public DateTime? FechaFin { get; set; }

        public TimeSpan HoraEntrada { get; set; }

        public TimeSpan HoraSalida { get; set; }

        public bool SalidaDiaSiguiente { get; set; }

        public DateTime? FechaHoraInicioEfectiva { get; set; }

        public DateTime? FechaHoraFinEfectiva { get; set; }

        public byte[] RowVersion { get; set; } =
            Array.Empty<byte>();
    }
}