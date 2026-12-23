namespace CerberusBusinessService.Models.DTO.ServicioSupervisor
{
    public class MovimientoServicioSupervisorResponse
    {
        public long ServicioSupervisorMovimientoId { get; set; }

        public int ServicioId { get; set; }

        public long ServicioSupervisorAnteriorId { get; set; }

        public long? ServicioSupervisorNuevoId { get; set; }

        public string TipoMovimiento { get; set; } =
            string.Empty;

        public DateTime FechaHoraEfectiva { get; set; }

        public string RowVersionAnterior { get; set; } =
            string.Empty;

        public string? RowVersionNueva { get; set; }
    }
}