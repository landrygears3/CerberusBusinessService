namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioCoberturaIntervaloResponse
    {
        public int ServicioId { get; set; }

        public DateTime FechaConsulta { get; set; }

        public DateTime InicioEfectivo { get; set; }

        public DateTime FinEfectivo { get; set; }

        public int CantidadGuardias { get; set; }

        public int DuracionMinutos { get; set; }
    }
}