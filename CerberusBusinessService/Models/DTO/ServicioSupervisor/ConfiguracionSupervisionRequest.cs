namespace CerberusBusinessService.Models.DTO.ServicioSupervisor
{
    public class ConfiguracionSupervisionRequest
    {
        public int ServicioId { get; set; }

        public DateTime? FechaConsulta { get; set; }

        public bool IncluirHistorial { get; set; }
    }
}