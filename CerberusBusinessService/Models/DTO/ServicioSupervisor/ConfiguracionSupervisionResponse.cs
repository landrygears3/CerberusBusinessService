namespace CerberusBusinessService.Models.DTO.ServicioSupervisor
{
    public class ConfiguracionSupervisionResponse
    {
        public int ServicioId { get; set; }

        public DateTime FechaConsultaEfectiva { get; set; }

        public bool IncluirHistorial { get; set; }

        public List<ConfiguracionAsignacionSupervisorDto>
            Asignaciones
        { get; set; } = new();

        public List<IntervaloEfectivoSupervisorDto>
            IntervalosEfectivos
        { get; set; } = new();

        public List<MotivoMovimientoSupervisorDto>
            Motivos
        { get; set; } = new();

        public List<HistorialMovimientoSupervisorDto>
            Movimientos
        { get; set; } = new();
    }

    public class ConfiguracionAsignacionSupervisorDto
    {
        public long ServicioSupervisorId { get; set; }

        public int ServicioId { get; set; }

        public int SupervisorEmpleadoId { get; set; }

        public string? NumeroUsuario { get; set; }

        public string? NombreSupervisor { get; set; }

        public DateTime FechaInicio { get; set; }

        public DateTime? FechaFin { get; set; }

        public TimeSpan HoraEntrada { get; set; }

        public TimeSpan HoraSalida { get; set; }

        public bool SalidaDiaSiguiente { get; set; }

        public DateTime? FechaHoraInicioEfectiva { get; set; }

        public DateTime? FechaHoraFinEfectiva { get; set; }

        public bool TieneIntervalosDia { get; set; }

        public string? TipoMovimientoCierre { get; set; }

        public string RowVersion { get; set; } =
            string.Empty;

        public string UsuarioAlta { get; set; } =
            string.Empty;

        public DateTime FechaAlta { get; set; }

        public string? UsuarioModificacion { get; set; }

        public DateTime? FechaModificacion { get; set; }
    }

    public class IntervaloEfectivoSupervisorDto
    {
        public long ServicioSupervisorId { get; set; }

        public int ServicioId { get; set; }

        public int SupervisorEmpleadoId { get; set; }

        public DateTime FechaOperativa { get; set; }

        public DateTime InicioOriginal { get; set; }

        public DateTime FinOriginal { get; set; }

        public DateTime InicioJornada { get; set; }

        public DateTime FinJornada { get; set; }

        public DateTime InicioEfectivo { get; set; }

        public DateTime FinEfectivo { get; set; }

        public int DuracionEfectivaSegundos { get; set; }

        public bool ProvieneDiaAnterior { get; set; }
    }

    public class MotivoMovimientoSupervisorDto
    {
        public int MotivoMovimientoSupervisorId { get; set; }

        public string Clave { get; set; } =
            string.Empty;

        public string Nombre { get; set; } =
            string.Empty;

        public string? Descripcion { get; set; }
    }

    public class HistorialMovimientoSupervisorDto
    {
        public long ServicioSupervisorMovimientoId { get; set; }

        public int ServicioId { get; set; }

        public long ServicioSupervisorAnteriorId { get; set; }

        public long? ServicioSupervisorNuevoId { get; set; }

        public string TipoMovimiento { get; set; } =
            string.Empty;

        public int MotivoMovimientoSupervisorId { get; set; }

        public string? MotivoNombre { get; set; }

        public string Detalle { get; set; } =
            string.Empty;

        public DateTime FechaHoraEfectiva { get; set; }

        public string EstadoAnteriorJson { get; set; } =
            string.Empty;

        public string EstadoPosteriorJson { get; set; } =
            string.Empty;

        public string UsuarioAlta { get; set; } =
            string.Empty;

        public DateTime FechaAlta { get; set; }
    }
}