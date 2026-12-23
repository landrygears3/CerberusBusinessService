namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioPuestoVigenciaResponse
    {
        public long ServicioPuestoVigenciaId { get; set; }

        public int ServicioPuestoId { get; set; }

        public string NombrePuesto { get; set; } = string.Empty;

        public string? Descripcion { get; set; }

        public string? Direccion { get; set; }

        public decimal? Latitud { get; set; }

        public decimal? Longitud { get; set; }

        public int? RadioEntradaMetros { get; set; }

        public DateTime FechaInicioVigencia { get; set; }

        public DateTime? FechaFinVigencia { get; set; }

        public bool Estatus { get; set; }

        public bool EsCancelada { get; set; }

        public bool EsMigracion { get; set; }

        public DateTime FechaAlta { get; set; }

        public string UsuarioAlta { get; set; } = string.Empty;

        public DateTime? FechaModificacion { get; set; }

        public string? UsuarioModificacion { get; set; }

        public bool RequisitosConfigurados { get; set; }

        public ServicioPuestoRequisitosResponse? Requisitos
        {
            get;
            set;
        }
    }
}