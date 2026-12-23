namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class CommitServicioRequest
    {
        public int ServicioId { get; set; }

        public int ClienteId { get; set; }

        public string NombreServicio { get; set; } = string.Empty;

        public string? Descripcion { get; set; }

        public int TipoServicioId { get; set; }

        public int IdActividadServ { get; set; } = 1;

        public string? Direccion { get; set; }

        public decimal? Latitud { get; set; }

        public decimal? Longitud { get; set; }

        public int? RadioEntradaMetros { get; set; }

        public bool EsEventual { get; set; }

        public List<ServicioPuestoRequest> Puestos { get; set; } = new();

        // Compatibilidad temporal con el modelo anterior.

        public List<ServicioHorarioRequest> Horarios { get; set; } = new();

        public List<ServicioTurnoRequest> Turnos { get; set; } = new();
    }
}