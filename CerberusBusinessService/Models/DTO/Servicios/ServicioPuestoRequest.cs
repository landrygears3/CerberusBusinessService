namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioPuestoRequest
    {
        public int ServicioPuestoId { get; set; }

        public string NombrePuesto { get; set; } = string.Empty;

        public string? Descripcion { get; set; }

        public string? Direccion { get; set; }

        public decimal? Latitud { get; set; }

        public decimal? Longitud { get; set; }

        public int? RadioEntradaMetros { get; set; }

        public List<ServicioHorarioRequest> Horarios
        {
            get;
            set;
        } = new();

        public List<ServicioTurnoRequest> Turnos
        {
            get;
            set;
        } = new();

        public ServicioPuestoRequisitosRequest? Requisitos
        {
            get;
            set;
        }
    }
}