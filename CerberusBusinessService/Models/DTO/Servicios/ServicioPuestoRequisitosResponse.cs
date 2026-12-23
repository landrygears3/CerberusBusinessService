namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioPuestoRequisitosResponse
    {
        public List<ServicioPuestoEquipoResponse> Equipo
        {
            get;
            set;
        } = new();

        public ServicioPuestoPerfilResponse? Perfil
        {
            get;
            set;
        }

        public List<ServicioPuestoDocumentoResponse> Documentos
        {
            get;
            set;
        } = new();

        public List<ServicioPuestoConsignaResponse> Consignas
        {
            get;
            set;
        } = new();
    }

    public class ServicioPuestoEquipoResponse
    {
        public long ServicioPuestoRequisitoEquipoId { get; set; }

        public long ServicioPuestoVigenciaId { get; set; }

        public int IdObjeto { get; set; }

        public string? DescripcionEquipo { get; set; }

        public int Cantidad { get; set; }

        public bool RequiereNumeroSerie { get; set; }

        public string? NumeroSerie { get; set; }
    }

    public class ServicioPuestoPerfilResponse
    {
        public long ServicioPuestoVigenciaId { get; set; }

        public int? EscolaridadId { get; set; }

        public string? DescripcionPerfil { get; set; }
    }

    public class ServicioPuestoDocumentoResponse
    {
        public long ServicioPuestoVigenciaId { get; set; }

        public int IdDocumento { get; set; }

        public bool RequiereVigencia { get; set; }

        public bool RequiereExpedicion { get; set; }

        public string? DescripcionRequisito { get; set; }
    }

    public class ServicioPuestoConsignaResponse
    {
        public long ServicioPuestoConsignaId { get; set; }

        public long ServicioPuestoVigenciaId { get; set; }

        public int Orden { get; set; }

        public string Descripcion { get; set; } = string.Empty;

        public bool EsObligatoria { get; set; }

        public bool RequiereEnterado { get; set; }
    }
}