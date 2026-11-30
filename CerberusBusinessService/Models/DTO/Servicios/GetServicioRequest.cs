
namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class GetServicioRequest
    {
        public int ServicioId { get; set; }
        public bool IncluirHistorial { get; set; }
    }
}
