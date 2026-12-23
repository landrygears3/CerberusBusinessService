namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioResponse
    {
        public int ServicioId { get; set; }

        public int ClienteId { get; set; }

        public string NombreServicio { get; set; } = string.Empty;

        public string? Descripcion { get; set; }

        public int Estatus { get; set; }

        public DateTime FechaAlta { get; set; }

        public int TipoServicioId { get; set; }

        public string TipoServicioClave { get; set; } = string.Empty;

        public string TipoServicioNombre { get; set; } = string.Empty;

        public int CantidadEmpleadosRequeridos { get; set; }

        public int IdActividadServ { get; set; }

        public string? Direccion { get; set; }

        public decimal? Latitud { get; set; }

        public decimal? Longitud { get; set; }

        public int? RadioEntradaMetros { get; set; }

        public bool EsEventual { get; set; }

        public DateTime FechaConsultaEfectiva { get; set; }

        public int CantidadGuardiasRequeridosDia { get; set; }

        public List<ServicioPuestoResponse> Puestos
        {
            get;
            set;
        } = new();

        public List<ServicioHorarioResponse> Horarios
        {
            get;
            set;
        } = new();

        public List<ServicioTurnoResponse> Turnos
        {
            get;
            set;
        } = new();

        public List<ServicioIntervaloEfectivoResponse> HorariosEfectivos
        {
            get;
            set;
        } = new();

        public List<ServicioIntervaloEfectivoResponse> TurnosEfectivos
        {
            get;
            set;
        } = new();

        public List<ServicioCoberturaIntervaloResponse> CoberturaConsolidada
        {
            get;
            set;
        } = new();
    }
}