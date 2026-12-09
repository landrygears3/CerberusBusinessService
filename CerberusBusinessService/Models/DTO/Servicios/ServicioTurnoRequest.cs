namespace CerberusBusinessService.Models.DTO.Servicios
{
    public class ServicioTurnoRequest
    {
        public string NombreTurno { get; set; } = string.Empty;
        public byte DiaSemana { get; set; }
        public TimeSpan HoraEntrada { get; set; }
        public TimeSpan HoraSalida { get; set; }
        public bool CruzaDia { get; set; }
        public bool Es24Horas { get; set; }
        public int DescansoMinutos { get; set; }
        public int CantidadGuardias { get; set; }
        public DateTime FechaInicioVigencia { get; set; }
    }
}