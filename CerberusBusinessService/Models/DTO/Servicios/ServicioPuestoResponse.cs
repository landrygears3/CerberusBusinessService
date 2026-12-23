namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioPuestoResponse
    {
        public int ServicioPuestoId { get; set; }

        public int ServicioId { get; set; }

        public long? ServicioPuestoVigenciaId { get; set; }

        public bool TieneVigencia { get; set; }

        public string NombrePuesto { get; set; } = string.Empty;

        public string? Descripcion { get; set; }

        public string? Direccion { get; set; }

        public decimal? Latitud { get; set; }

        public decimal? Longitud { get; set; }

        public int? RadioEntradaMetros { get; set; }

        public bool Estatus { get; set; }

        public bool? EsMigracion { get; set; }

        public DateTime? FechaInicioVigencia { get; set; }

        public DateTime? FechaFinVigencia { get; set; }

        public DateTime FechaAlta { get; set; }

        public string UsuarioAlta { get; set; } = string.Empty;

        public DateTime? FechaModificacion { get; set; }

        public string? UsuarioModificacion { get; set; }

        public bool? RequisitosConfigurados { get; set; }

        public ServicioPuestoRequisitosResponse? Requisitos
        {
            get;
            set;
        }

        public List<ServicioPuestoVigenciaResponse> Vigencias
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
    }
}