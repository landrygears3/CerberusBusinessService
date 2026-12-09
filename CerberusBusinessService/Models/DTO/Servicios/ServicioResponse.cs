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

        // Cantidad máxima de guardias de la configuración semanal
        // vigente en la fecha consultada.
        public int CantidadEmpleadosRequeridos { get; set; }

        public int IdActividadServ { get; set; }

        public string? Direccion { get; set; }

        public decimal? Latitud { get; set; }

        public decimal? Longitud { get; set; }

        public int? RadioEntradaMetros { get; set; }

        public bool EsEventual { get; set; }

        // Fecha utilizada para resolver los intervalos efectivos.
        public DateTime FechaConsultaEfectiva { get; set; }

        // Cantidad máxima simultánea de guardias requeridos
        // durante la fecha consultada.
        public int CantidadGuardiasRequeridosDia { get; set; }

        // Configuración semanal.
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

        // Intervalos efectivos de la fecha consultada.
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
    }
}