
namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class CommitServicioResponse
    {
        public int ServicioId { get; set; }
        public bool EsNuevo { get; set; }
        public List<string> Advertencias { get; set; } = new();
    }
}
