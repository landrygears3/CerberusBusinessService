namespace CerberusBusinessService.Models.DTO.ServicioSupervisor
{
    public class MovimientoServicioSupervisorRequest
    {
        public int ServicioId { get; set; }

        public long ServicioSupervisorId { get; set; }

        public string TipoMovimiento { get; set; } =
            string.Empty;

        public int MotivoMovimientoSupervisorId { get; set; }

        public string Detalle { get; set; } =
            string.Empty;

        public DateTime? FechaHoraEfectiva { get; set; }

        public string RowVersion { get; set; } =
            string.Empty;

        public AsignacionServicioSupervisorRequest?
            NuevaAsignacion
        { get; set; }
    }
}