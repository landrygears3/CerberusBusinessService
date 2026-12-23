namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioIntervaloEfectivoResponse
    {
        public string Tipo { get; set; } = string.Empty;

        public int ServicioId { get; set; }

        public int? ServicioPuestoId { get; set; }

        public long RegistroId { get; set; }

        public string? Nombre { get; set; }

        public DateTime FechaOperativa { get; set; }

        public bool CruzaDia { get; set; }

        public bool Es24Horas { get; set; }

        public int? CantidadGuardias { get; set; }

        public DateTime FechaInicioVigencia { get; set; }

        public DateTime? FechaFinVigencia { get; set; }

        public DateTime InicioOriginal { get; set; }

        public DateTime FinOriginal { get; set; }

        public DateTime InicioEfectivo { get; set; }

        public DateTime FinEfectivo { get; set; }

        public int DuracionEfectivaMinutos { get; set; }

        public bool ProvieneDiaAnterior { get; set; }

        public bool InicioDiferido { get; set; }
    }
}