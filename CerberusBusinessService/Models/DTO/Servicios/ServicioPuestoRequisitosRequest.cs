namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioPuestoRequisitosRequest
    {
        public List<ServicioPuestoEquipoRequest> Equipo
        {
            get;
            set;
        } = new();

        public ServicioPuestoPerfilRequest? Perfil { get; set; }

        public List<ServicioPuestoDocumentoRequest> Documentos
        {
            get;
            set;
        } = new();

        public List<ServicioPuestoConsignaRequest> Consignas
        {
            get;
            set;
        } = new();
    }

    public class ServicioPuestoEquipoRequest
    {
        public int IdObjeto { get; set; }

        public string? DescripcionEquipo { get; set; }

        public int Cantidad { get; set; }

        public bool RequiereNumeroSerie { get; set; }

        public string? NumeroSerie { get; set; }
    }

    public class ServicioPuestoPerfilRequest
    {
        public int? EscolaridadId { get; set; }

        public string? DescripcionPerfil { get; set; }
    }

    public class ServicioPuestoDocumentoRequest
    {
        public int IdDocumento { get; set; }

        public string? DescripcionRequisito { get; set; }
    }

    public class ServicioPuestoConsignaRequest
    {
        public int Orden { get; set; }

        public string Descripcion { get; set; } = string.Empty;

        public bool EsObligatoria { get; set; } = true;

        public bool RequiereEnterado { get; set; } = true;
    }
}