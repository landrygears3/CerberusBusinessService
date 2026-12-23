using Amazon.Runtime.Internal;
using CerberusBusinessService.Functions.Asistencias;
using CerberusBusinessService.Models.DTO;
using CerberusBusinessService.Models.DTO.ServicioSupervisor;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace CerberusBusinessService.Functions.ServicioSupervisor
{
    public class ServicioSupervisorFunctions
    {
        #region CONSTANTES

        private const int ESTATUS_OK = 1;
        private const int ESTATUS_SIN_RELEVO = 2;
        private const int ESTATUS_FALTA_SUPERVISION = 3;

        private const int SEGUNDOS_DIA = 86400;

        #endregion

        #region PROPIEDADES

        private readonly string _csCerberus;

        #endregion

        #region CONSTRUCTOR

        public ServicioSupervisorFunctions(
            IConfiguration config)
        {
            _csCerberus =
                config.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException(
                    "No existe la cadena DefaultConnection.");
        }

        #endregion

        #region OBTENER SERVICIOS ASIGNADOS

        public async Task<
            ResponseModel<List<ServicioSupervisorListadoResponse>>>
            ObtenerServiciosAsignadosAsync(
                string numeroUsuario,
                DateTime? fechaConsulta,
                CancellationToken ct)
        {
            ResponseModel<List<ServicioSupervisorListadoResponse>> response =
                new ResponseModel<List<ServicioSupervisorListadoResponse>>();

            if (string.IsNullOrWhiteSpace(numeroUsuario))
            {
                response.isSuccess = false;
                response.code = 401;

                response.message =
                    "No fue posible identificar al supervisor autenticado.";

                response.data = null;

                return response;
            }

            if (fechaConsulta.HasValue &&
                (
                    fechaConsulta.Value.Date == DateTime.MinValue.Date ||

                    fechaConsulta.Value.Date == DateTime.MaxValue.Date
                ))
            {
                response.isSuccess = false;
                response.code = 400;

                response.message =
                    "La fecha de consulta no es válida.";

                response.data = null;

                return response;
            }

            try
            {
                using var conn =
                    new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                #region IDENTIFICAR EMPLEADO

                const string sqlEmpleado = @"
SELECT TOP (1)
    ID

FROM dbo.DatosGeneralesEmpleado

WHERE LTRIM(RTRIM(UsuarioAsignado)) =
    @NumeroUsuario

ORDER BY ID DESC;";

                int? supervisorEmpleadoId =
                    await conn.ExecuteScalarAsync<int?>(
                        new CommandDefinition(
                            sqlEmpleado,
                            new
                            {
                                NumeroUsuario =
                                    numeroUsuario.Trim()
                            },
                            cancellationToken: ct));

                if (!supervisorEmpleadoId.HasValue)
                {
                    response.isSuccess = false;
                    response.code = 404;

                    response.message =
                        "No existe un empleado relacionado con el usuario autenticado.";

                    response.data = null;

                    return response;
                }

                #endregion

                #region OBTENER SERVICIOS EFECTIVOS

                const string sql = @"
DECLARE @FechaHoraActual DATETIME2 =
    SYSDATETIME();

DECLARE @FechaActual DATE =
    CONVERT(DATE, @FechaHoraActual);

DECLARE @FechaEfectiva DATE =
    COALESCE(
        CONVERT(DATE, @FechaConsulta),
        @FechaActual
    );

;WITH ServiciosAsignados AS
(
    SELECT
        J.ServicioId,

        COUNT(
            DISTINCT J.ServicioSupervisorId
        ) AS CantidadAsignacionesDia

    FROM dbo.FN_Servicio_SupervisionJornadas
    (
        NULL,
        @SupervisorEmpleadoId,
        @FechaEfectiva
    ) J

    GROUP BY
        J.ServicioId
)
SELECT

    S.ServicioId,

    S.NombreServicio,

    S.Descripcion,

    S.Direccion,

    @FechaEfectiva AS FechaConsultaEfectiva,

    SA.CantidadAsignacionesDia,

    CONVERT(
        BIT,
        CASE
            WHEN @FechaEfectiva = @FechaActual
                THEN 1
            ELSE 0
        END
    ) AS EsEstatusActual,

    CASE

        WHEN @FechaEfectiva <> @FechaActual
            THEN 0

        WHEN I.SinRelevo = 1
            THEN @EstatusSinRelevo

        WHEN I.FaltaSupervision = 1
            THEN @EstatusFaltaSupervision

        ELSE @EstatusOk

    END AS Estatus,

    CASE

        WHEN @FechaEfectiva <> @FechaActual
            THEN N'Estatus operativo no evaluado para esta fecha'

        WHEN I.SinRelevo = 1
            AND I.FaltaSupervision = 1
            THEN N'Sin relevo +1'

        WHEN I.SinRelevo = 1
            THEN N'Sin relevo'

        WHEN I.FaltaSupervision = 1
            THEN N'Falta supervisión'

        ELSE N'Ok'

    END AS EstatusDesc

FROM ServiciosAsignados SA

INNER JOIN dbo.Servicio S
    ON S.ServicioId = SA.ServicioId

CROSS APPLY
(
    SELECT

        CASE
            WHEN EXISTS
            (
                SELECT 1

                FROM dbo.SolicitudRelevoNoPlaneado SR

                INNER JOIN dbo.ServicioEmpleado SE
                    ON SE.ServicioEmpleadoId =
                        SR.ServicioEmpleadoAfectadoId

                INNER JOIN dbo.CAT_RelevoNoPlaneadoEstatus ER
                    ON ER.RelevoNoPlaneadoEstatusId =
                        SR.RelevoNoPlaneadoEstatusId

                WHERE SE.ServicioId = S.ServicioId

                    AND ER.Clave IN
                    (
                        'PENDIENTE_ASIGNACION',
                        'EN_PROCESO'
                    )

                    AND SR.FechaHoraFinCobertura >
                        @FechaHoraActual
            )
                THEN 1
            ELSE 0

        END AS SinRelevo,

        CASE
            WHEN EXISTS
            (
                SELECT 1

                FROM dbo.Asistencia A

                WHERE A.ServicioId = S.ServicioId

                    AND A.Estatus = 3

                    AND A.FechaHoraCheckOut IS NULL
            )
                THEN 1
            ELSE 0

        END AS FaltaSupervision

) I

ORDER BY

    CASE
        WHEN @FechaEfectiva <> @FechaActual
            THEN 3
        WHEN I.SinRelevo = 1
            THEN 1
        WHEN I.FaltaSupervision = 1
            THEN 2
        ELSE 3
    END,

    S.NombreServicio;";

                var result =
                    await conn.QueryAsync<
                        ServicioSupervisorListadoResponse>(
                        new CommandDefinition(
                            sql,
                            new
                            {
                                SupervisorEmpleadoId =
                                    supervisorEmpleadoId.Value,

                                FechaConsulta =
                                    fechaConsulta?.Date,

                                EstatusOk =
                                    ESTATUS_OK,

                                EstatusSinRelevo =
                                    ESTATUS_SIN_RELEVO,

                                EstatusFaltaSupervision =
                                    ESTATUS_FALTA_SUPERVISION
                            },
                            cancellationToken: ct));

                #endregion

                response.isSuccess = true;
                response.code = 200;

                response.message =
                    "Servicios asignados al supervisor obtenidos correctamente.";

                response.desc = null;

                response.data =
                    result.ToList();

                return response;
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error al obtener los servicios asignados al supervisor.";

                response.desc = ex.Message;
                response.data = null;

                return response;
            }
        }

        #endregion

        #region ASIGNAR SERVICIOS

        public async Task<
            ResponseModel<AsignarServiciosSupervisorResponse>>
            AsignarServiciosAsync(
                AsignarServiciosSupervisorRequest request,
                string numeroUsuario,
                CancellationToken ct)
        {
            ResponseModel<AsignarServiciosSupervisorResponse> response =
                new ResponseModel<AsignarServiciosSupervisorResponse>();

            ResponseModel<AsignarServiciosSupervisorResponse> Fallo(
                int codigo,
                string mensaje,
                string? detalle = null)
            {
                response.isSuccess = false;
                response.code = codigo;
                response.message = mensaje;
                response.desc = detalle;
                response.data = null;

                return response;
            }

            #region VALIDAR REQUEST

            if (request == null)
            {
                return Fallo(
                    400,
                    "El request es obligatorio.");
            }

            if (request.ServicioId <= 0)
            {
                return Fallo(
                    400,
                    "ServicioId es obligatorio.");
            }

            if (request.Supervisores == null ||
                request.Supervisores.Count == 0)
            {
                return Fallo(
                    400,
                    "Debe enviar al menos un supervisor.");
            }

            if (string.IsNullOrWhiteSpace(numeroUsuario))
            {
                return Fallo(
                    401,
                    "No fue posible identificar al usuario autenticado.");
            }

            string? errorRequest =
                ValidarRequestAsignacion(request);

            if (errorRequest != null)
            {
                return Fallo(
                    400,
                    errorRequest);
            }

            DateTime fechaInicio =
                request.Supervisores[0].FechaInicio.Date;

            DateTime? fechaFin =
                request.Supervisores[0].FechaFin?.Date;

            if (request.Supervisores.Any(x =>
                x.FechaInicio.Date != fechaInicio ||
                x.FechaFin?.Date != fechaFin))
            {
                return Fallo(
                    400,
                    "Todos los turnos enviados deben tener la misma vigencia.");
            }

            foreach (var supervisor in request.Supervisores)
            {
                if (supervisor.HoraEntrada < TimeSpan.Zero ||
                    supervisor.HoraEntrada >= TimeSpan.FromDays(1) ||
                    supervisor.HoraSalida < TimeSpan.Zero ||
                    supervisor.HoraSalida >= TimeSpan.FromDays(1))
                {
                    return Fallo(
                        400,
                        "Los horarios deben estar comprendidos entre 00:00:00 y 23:59:59.");
                }

                if (
                    supervisor.HoraEntrada.Ticks %
                        TimeSpan.TicksPerSecond != 0 ||

                    supervisor.HoraSalida.Ticks %
                        TimeSpan.TicksPerSecond != 0)
                {
                    return Fallo(
                        400,
                        "Los horarios deben tener una precisión máxima de segundos.");
                }
            }

            if (fechaInicio >= DateTime.MaxValue.Date.AddDays(-1) ||
                (
                    fechaFin.HasValue &&
                    fechaFin.Value >= DateTime.MaxValue.Date.AddDays(-1)
                ))
            {
                return Fallo(
                    400,
                    "Las fechas de vigencia exceden el límite permitido.");
            }

            #endregion

            try
            {
                using var conn =
                    new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                using var transaction =
                    conn.BeginTransaction();

                #region VALIDAR FECHA DE OPERACION

                const string sqlFechaActual = @"
SELECT CONVERT(DATE, SYSDATETIME());";

                DateTime fechaActual =
                    await conn.ExecuteScalarAsync<DateTime>(
                        new CommandDefinition(
                            sqlFechaActual,
                            transaction: transaction,
                            cancellationToken: ct));

                if (fechaInicio < fechaActual.Date)
                {
                    return Fallo(
                        400,
                        "No se permite registrar asignaciones retroactivas.");
                }

                #endregion

                #region VALIDAR SERVICIO

                const string sqlServicio = @"
SELECT
    CONVERT(INT, Estatus)
FROM dbo.Servicio
    WITH (UPDLOCK, HOLDLOCK)
WHERE ServicioId = @ServicioId;";

                int? estatusServicio =
                    await conn.ExecuteScalarAsync<int?>(
                        new CommandDefinition(
                            sqlServicio,
                            new
                            {
                                request.ServicioId
                            },
                            transaction,
                            cancellationToken: ct));

                if (!estatusServicio.HasValue)
                {
                    return Fallo(
                        404,
                        "No existe el servicio indicado.");
                }

                if (estatusServicio.Value != 1)
                {
                    return Fallo(
                        409,
                        "El servicio se encuentra inactivo.");
                }

                #endregion

                #region VALIDAR SUPERVISORES

                int[] supervisoresId =
                    request.Supervisores
                        .Select(x => x.SupervisorEmpleadoId)
                        .Distinct()
                        .ToArray();

                const string sqlSupervisores = @"
SELECT DISTINCT
    E.ID
FROM dbo.DatosGeneralesEmpleado E
WHERE E.ID IN @SupervisoresId;";

                var supervisoresExistentes =
                    (
                        await conn.QueryAsync<int>(
                            new CommandDefinition(
                                sqlSupervisores,
                                new
                                {
                                    SupervisoresId = supervisoresId
                                },
                                transaction,
                                cancellationToken: ct))
                    ).ToHashSet();

                var supervisoresNoExistentes =
                    supervisoresId
                        .Where(x =>
                            !supervisoresExistentes.Contains(x))
                        .ToArray();

                if (supervisoresNoExistentes.Length > 0)
                {
                    return Fallo(
                        404,
                        "Uno o más empleados no existen.",
                        $"EmpleadoId: {string.Join(", ", supervisoresNoExistentes)}.");
                }

                const string sqlSupervisoresElegibles = @"
SELECT DISTINCT
    E.ID
FROM dbo.DatosGeneralesEmpleado E

INNER JOIN CerberusConfig.dbo.AspNetUsers U
    ON U.NumeroUsuario COLLATE DATABASE_DEFAULT =
       E.UsuarioAsignado COLLATE DATABASE_DEFAULT

INNER JOIN CerberusConfig.dbo.Personas P
    ON P.AspNetUserId = U.Id

INNER JOIN CerberusConfig.dbo.PersonaRol PR
    ON PR.PersonaId = P.Id

INNER JOIN CerberusConfig.dbo.Roles R
    ON R.Id = PR.RolId

WHERE E.ID IN @SupervisoresId

    AND U.IsActive = 1
    AND P.Activo = 1
    AND R.Activo = 1

    AND UPPER(
        LTRIM(
            RTRIM(R.Nombre)
        )
    ) COLLATE DATABASE_DEFAULT = @RolSupervisor;";

                var supervisoresElegibles =
                    (
                        await conn.QueryAsync<int>(
                            new CommandDefinition(
                                sqlSupervisoresElegibles,
                                new
                                {
                                    SupervisoresId = supervisoresId,
                                    RolSupervisor = "SUPERVISOR"
                                },
                                transaction,
                                cancellationToken: ct))
                    ).ToHashSet();

                var supervisoresNoElegibles =
                    supervisoresId
                        .Where(x =>
                            !supervisoresElegibles.Contains(x))
                        .ToArray();

                if (supervisoresNoElegibles.Length > 0)
                {
                    return Fallo(
                        409,
                        "Uno o más empleados no son elegibles para supervisión operativa.",
                        $"EmpleadoId: {string.Join(", ", supervisoresNoElegibles)}.");
                }

                #endregion

                #region VALIDAR EXCLUSIVIDAD OFICINA

                foreach (
                    var supervisor in request.Supervisores
                        .OrderBy(x => x.SupervisorEmpleadoId))
                {
                    string? errorExclusividad =
                        await ExclusividadOficinaFunctions
                            .ValidarAsignacionOperativaAsync(
                                conn,
                                transaction,
                                supervisor.SupervisorEmpleadoId,
                                supervisor.FechaInicio.Date,
                                supervisor.FechaFin?.Date,
                                ct);

                    if (errorExclusividad != null)
                    {
                        return Fallo(
                            409,
                            "El supervisor no puede recibir esta asignación.",
                            errorExclusividad);
                    }
                }

                #endregion

                #region INSERTAR ASIGNACIONES

                const string sqlInsert = @"
INSERT INTO dbo.ServicioSupervisor
(
    ServicioId,
    SupervisorEmpleadoId,
    FechaInicio,
    FechaFin,
    HoraEntrada,
    HoraSalida,
    SalidaDiaSiguiente,
    UsuarioAlta
)
OUTPUT INSERTED.ServicioSupervisorId
VALUES
(
    @ServicioId,
    @SupervisorEmpleadoId,
    @FechaInicio,
    @FechaFin,
    @HoraEntrada,
    @HoraSalida,
    @SalidaDiaSiguiente,
    @UsuarioAlta
);";

                List<long> nuevasAsignacionesId =
                    new List<long>();

                foreach (var supervisor in request.Supervisores)
                {
                    long asignacionId =
                        await conn.ExecuteScalarAsync<long>(
                            new CommandDefinition(
                                sqlInsert,
                                new
                                {
                                    request.ServicioId,

                                    supervisor.SupervisorEmpleadoId,

                                    FechaInicio =
                                        supervisor.FechaInicio.Date,

                                    FechaFin =
                                        supervisor.FechaFin?.Date,

                                    supervisor.HoraEntrada,

                                    supervisor.HoraSalida,

                                    supervisor.SalidaDiaSiguiente,

                                    UsuarioAlta =
                                        numeroUsuario.Trim()
                                },
                                transaction,
                                cancellationToken: ct));

                    nuevasAsignacionesId.Add(asignacionId);
                }

                #endregion

                #region VALIDAR INTERVALOS EFECTIVOS

                foreach (long asignacionId in nuevasAsignacionesId)
                {
                    string? errorIntervalos =
                        await conn.QueryFirstOrDefaultAsync<string>(
                            new CommandDefinition(
                                "dbo.SP_ServicioSupervisor_ValidarAsignacion",
                                new
                                {
                                    ServicioSupervisorId = asignacionId
                                },
                                transaction,
                                commandType:
                                    System.Data.CommandType.StoredProcedure,
                                cancellationToken: ct));

                    if (!string.IsNullOrWhiteSpace(errorIntervalos))
                    {
                        return Fallo(
                            409,
                            "La distribución de supervisores no es válida.",
                            errorIntervalos);
                    }
                }

                #endregion

                #region COMMIT

                transaction.Commit();

                #endregion

                #region RESPONSE

                response.isSuccess = true;
                response.code = 200;

                response.message =
                    "Supervisores asignados correctamente al servicio.";

                response.desc = null;

                response.data =
                    new AsignarServiciosSupervisorResponse
                    {
                        ServicioId = request.ServicioId,

                        AsignacionesInsertadas =
                            nuevasAsignacionesId.Count
                    };

                return response;

                #endregion
            }
            catch (SqlException ex)
                when (ex.Number == 2601 || ex.Number == 2627)
            {
                return Fallo(
                    409,
                    "Ya existe una asignación que impide registrar el supervisor.",
                    "Verifique las asignaciones abiertas del servicio.");
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException ex)
            {
                return Fallo(
                    500,
                    "Error SQL al asignar supervisores al servicio.",
                    ex.Message);
            }
            catch (Exception ex)
            {
                return Fallo(
                    500,
                    "Error al asignar supervisores al servicio.",
                    ex.Message);
            }
        }

        #endregion

        #region VALIDACIONES

        private string? ValidarRequestAsignacion(
            AsignarServiciosSupervisorRequest request)
        {
            if (request.Supervisores == null ||
                request.Supervisores.Count == 0)
            {
                return
                    "Debe enviar al menos un supervisor.";
            }

            if (request.Supervisores.Any(x => x == null))
            {
                return
                    "La distribución contiene asignaciones nulas.";
            }

            if (request.Supervisores.Any(x =>
                x.SupervisorEmpleadoId <= 0))
            {
                return
                    "SupervisorEmpleadoId debe ser mayor a cero.";
            }

            if (request.Supervisores
                .GroupBy(x => x.SupervisorEmpleadoId)
                .Any(x => x.Count() > 1))
            {
                return
                    "No se puede enviar al mismo supervisor más de una vez en la misma distribución.";
            }

            foreach (
                AsignacionServicioSupervisorRequest supervisor
                in request.Supervisores)
            {
                if (supervisor.FechaInicio == default)
                {
                    return
                        "FechaInicio es obligatoria para todos los supervisores.";
                }

                if (supervisor.FechaFin.HasValue &&
                    supervisor.FechaFin.Value.Date <
                        supervisor.FechaInicio.Date)
                {
                    return
                        "FechaFin no puede ser menor que FechaInicio.";
                }

                if (supervisor.HoraEntrada < TimeSpan.Zero ||
                    supervisor.HoraEntrada >= TimeSpan.FromDays(1) ||
                    supervisor.HoraSalida < TimeSpan.Zero ||
                    supervisor.HoraSalida >= TimeSpan.FromDays(1))
                {
                    return
                        "Los horarios deben estar comprendidos entre 00:00:00 y 23:59:59.";
                }

                if (supervisor.HoraEntrada.Ticks %
                        TimeSpan.TicksPerSecond != 0 ||

                    supervisor.HoraSalida.Ticks %
                        TimeSpan.TicksPerSecond != 0)
                {
                    return
                        "Los horarios deben tener una precisión máxima de segundos.";
                }

                long inicio =
                    (long)supervisor.HoraEntrada.TotalSeconds;

                long fin =
                    (long)supervisor.HoraSalida.TotalSeconds;

                if (supervisor.SalidaDiaSiguiente)
                {
                    fin += SEGUNDOS_DIA;
                }

                if (fin <= inicio)
                {
                    return
                        "HoraSalida debe ser posterior a HoraEntrada. " +
                        "Para turnos que terminan al día siguiente debe enviarse " +
                        "SalidaDiaSiguiente=true.";
                }

                if (fin - inicio > SEGUNDOS_DIA)
                {
                    return
                        "Un turno de supervisor no puede exceder 24 horas.";
                }
            }

            return null;
        }

        #endregion

        #region MOVIMIENTOS DE SUPERVISION

        public async Task<ResponseModel<MovimientoServicioSupervisorResponse>>
            RegistrarMovimientoAsync(
                MovimientoServicioSupervisorRequest request,
                string numeroUsuario,
                CancellationToken ct)
        {
            var response =
                new ResponseModel<MovimientoServicioSupervisorResponse>();

            ResponseModel<MovimientoServicioSupervisorResponse> Fallo(
                int codigo,
                string mensaje,
                string? detalle = null)
            {
                response.isSuccess = false;
                response.code = codigo;
                response.message = mensaje;
                response.desc = detalle;
                response.data = null;

                return response;
            }

            #region VALIDAR REQUEST

            if (request == null)
            {
                return Fallo(
                    400,
                    "El request es obligatorio.");
            }

            if (request.ServicioId <= 0 ||
                request.ServicioSupervisorId <= 0)
            {
                return Fallo(
                    400,
                    "Los identificadores del servicio y asignación son obligatorios.");
            }

            if (string.IsNullOrWhiteSpace(numeroUsuario) ||
                numeroUsuario.Trim().Length > 50)
            {
                return Fallo(
                    401,
                    "No fue posible identificar al usuario autenticado.");
            }

            string tipoMovimiento =
                (request.TipoMovimiento ?? string.Empty)
                    .Trim()
                    .ToUpperInvariant();

            if (tipoMovimiento != "MODIFICACION" &&
                tipoMovimiento != "SUSTITUCION" &&
                tipoMovimiento != "FINALIZACION" &&
                tipoMovimiento != "CANCELACION")
            {
                return Fallo(
                    400,
                    "TipoMovimiento no válido.");
            }

            if (request.MotivoMovimientoSupervisorId <= 0)
            {
                return Fallo(
                    400,
                    "El motivo del movimiento es obligatorio.");
            }

            if (string.IsNullOrWhiteSpace(request.Detalle) ||
                request.Detalle.Trim().Length > 1000)
            {
                return Fallo(
                    400,
                    "El detalle del movimiento es obligatorio y no debe exceder 1000 caracteres.");
            }

            bool requiereNuevaAsignacion =
                tipoMovimiento == "MODIFICACION" ||
                tipoMovimiento == "SUSTITUCION";

            if (requiereNuevaAsignacion &&
                request.NuevaAsignacion == null)
            {
                return Fallo(
                    400,
                    "Debe proporcionar la nueva asignación.");
            }

            if (!requiereNuevaAsignacion &&
                request.NuevaAsignacion != null)
            {
                return Fallo(
                    400,
                    "El movimiento no admite una nueva asignación.");
            }

            if (string.IsNullOrWhiteSpace(request.RowVersion))
            {
                return Fallo(
                    400,
                    "RowVersion es obligatorio.");
            }

            byte[] rowVersion;

            try
            {
                string version = request.RowVersion.Trim();

                if (version.StartsWith(
                    "0x",
                    StringComparison.OrdinalIgnoreCase))
                {
                    version = version[2..];
                }

                rowVersion =
                    Convert.FromHexString(version);

                if (rowVersion.Length != 8)
                {
                    return Fallo(
                        400,
                        "RowVersion debe contener 8 bytes.");
                }
            }
            catch (FormatException)
            {
                return Fallo(
                    400,
                    "RowVersion no tiene un formato hexadecimal válido.");
            }

            if (request.FechaHoraEfectiva.HasValue &&
                request.FechaHoraEfectiva.Value.Ticks %
                    TimeSpan.TicksPerSecond != 0)
            {
                return Fallo(
                    400,
                    "FechaHoraEfectiva debe tener una precisión máxima de segundos.");
            }

            #endregion

            try
            {
                using var conn =
                    new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                using var transaction =
                    conn.BeginTransaction();

                #region BLOQUEAR Y VALIDAR SERVICIO

                const string sqlServicio = @"
SELECT CONVERT(INT, Estatus)

FROM dbo.Servicio
    WITH (UPDLOCK, HOLDLOCK)

WHERE ServicioId = @ServicioId;";

                int? estatusServicio =
                    await conn.ExecuteScalarAsync<int?>(
                        new CommandDefinition(
                            sqlServicio,
                            new
                            {
                                request.ServicioId
                            },
                            transaction,
                            cancellationToken: ct));

                if (!estatusServicio.HasValue)
                {
                    return Fallo(
                        404,
                        "El servicio indicado no existe.");
                }

                if (requiereNuevaAsignacion &&
                    estatusServicio.Value != 1)
                {
                    return Fallo(
                        409,
                        "No se puede generar una nueva asignación en un servicio inactivo.");
                }

                #endregion

                #region FECHA HORA OFICIAL

                DateTime fechaHoraActual =
                    await conn.ExecuteScalarAsync<DateTime>(
                        new CommandDefinition(
                            @"SELECT CONVERT(
                        DATETIME2(0),
                        SYSDATETIME()
                    );",
                            transaction: transaction,
                            cancellationToken: ct));

                DateTime fechaHoraEfectiva =
                    request.FechaHoraEfectiva ??
                    fechaHoraActual;

                if (fechaHoraEfectiva < fechaHoraActual)
                {
                    return Fallo(
                        400,
                        "No se permiten movimientos retroactivos.");
                }

                if (fechaHoraEfectiva.Date >=
                    DateTime.MaxValue.Date.AddDays(-1))
                {
                    return Fallo(
                        400,
                        "La fecha efectiva excede el límite permitido.");
                }

                #endregion

                #region OBTENER ASIGNACION ANTERIOR

                const string sqlAsignacion = @"
SELECT
    ServicioSupervisorId,
    ServicioId,
    SupervisorEmpleadoId,
    FechaInicio,
    FechaFin,
    HoraEntrada,
    HoraSalida,
    SalidaDiaSiguiente,
    FechaHoraInicioEfectiva,
    FechaHoraFinEfectiva,
    RowVersion

FROM dbo.ServicioSupervisor

WHERE ServicioId = @ServicioId

    AND ServicioSupervisorId =
        @ServicioSupervisorId;";

                var anterior =
                    await conn.QueryFirstOrDefaultAsync<
                        ServicioSupervisorMovimientoDto>(
                        new CommandDefinition(
                            sqlAsignacion,
                            new
                            {
                                request.ServicioId,
                                request.ServicioSupervisorId
                            },
                            transaction,
                            cancellationToken: ct));

                if (anterior == null)
                {
                    return Fallo(
                        404,
                        "No existe la asignación indicada.");
                }

                if (!anterior.RowVersion.SequenceEqual(rowVersion))
                {
                    return Fallo(
                        409,
                        "La asignación fue modificada por otro usuario.");

                }

                if (anterior.FechaHoraFinEfectiva.HasValue)
                {
                    return Fallo(
                        409,
                        "La asignación ya tiene un movimiento de finalización registrado.");
                }

                #endregion

                #region VALIDAR VIGENCIA ORIGINAL

                DateTime fechaBase =
                    anterior.FechaInicio.Date;

                if (anterior.FechaHoraInicioEfectiva.HasValue &&
                    anterior.FechaHoraInicioEfectiva.Value.Date >
                        fechaBase)
                {
                    fechaBase =
                        anterior.FechaHoraInicioEfectiva.Value.Date;
                }

                const string sqlPrimerInicio = @"
SELECT MIN(J.InicioJornada)

FROM
(
    SELECT CONVERT(DATE, @FechaBase) AS Fecha

    UNION ALL

    SELECT DATEADD(
        DAY,
        CASE
            WHEN @FechaBase < '99991231'
                THEN 1
        END,
        @FechaBase
    )
) F

CROSS APPLY dbo.FN_Servicio_SupervisionJornadas
(
    @ServicioId,
    @SupervisorEmpleadoId,
    F.Fecha
) J

WHERE J.ServicioSupervisorId =
    @ServicioSupervisorId;";

                DateTime? primerInicio =
                    await conn.ExecuteScalarAsync<DateTime?>(
                        new CommandDefinition(
                            sqlPrimerInicio,
                            new
                            {
                                request.ServicioId,

                                request.ServicioSupervisorId,

                                anterior.SupervisorEmpleadoId,

                                FechaBase =
                                    fechaBase
                            },
                            transaction,
                            cancellationToken: ct));

                if (!primerInicio.HasValue)
                {
                    return Fallo(
                        409,
                        "La asignación original no tiene jornadas efectivas.");
                }

                DateTime? ultimoFin = null;

                if (anterior.FechaFin.HasValue)
                {
                    DateTime fechaFin =
                        anterior.FechaFin.Value.Date;

                    if (anterior.SalidaDiaSiguiente &&
                        fechaFin == DateTime.MaxValue.Date)
                    {
                        return Fallo(
                            409,
                            "La fecha final de la asignación excede el límite permitido.");
                    }

                    ultimoFin =
                        fechaFin.Add(anterior.HoraSalida);

                    if (anterior.SalidaDiaSiguiente)
                    {
                        ultimoFin =
                            ultimoFin.Value.AddDays(1);
                    }
                }

                if (ultimoFin.HasValue &&
                    fechaHoraEfectiva >= ultimoFin.Value)
                {
                    return Fallo(
                        409,
                        "La fecha efectiva es posterior o igual al fin de la asignación original.");
                }

                if (tipoMovimiento == "CANCELACION")
                {
                    if (fechaHoraActual >= primerInicio.Value ||
                        fechaHoraEfectiva > primerInicio.Value)
                    {
                        return Fallo(
                            409,
                            "Solo pueden cancelarse asignaciones que todavía no hayan iniciado.");
                    }

                    const string sqlAsistencias = @"
SELECT COUNT_BIG(*)

FROM dbo.Asistencia

WHERE ServicioSupervisorId =
    @ServicioSupervisorId;";

                    long asistencias =
                        await conn.ExecuteScalarAsync<long>(
                            new CommandDefinition(
                                sqlAsistencias,
                                new
                                {
                                    request.ServicioSupervisorId
                                },
                                transaction,
                                cancellationToken: ct));

                    if (asistencias > 0)
                    {
                        return Fallo(
                            409,
                            "La asignación tiene asistencias relacionadas y no puede cancelarse.");
                    }
                }

                if (tipoMovimiento == "FINALIZACION" &&
                    fechaHoraEfectiva <= primerInicio.Value)
                {
                    return Fallo(
                        409,
                        "La finalización debe ser posterior al inicio efectivo de la asignación.");
                }

                #endregion

                #region VALIDAR MOTIVO

                const string sqlMotivo = @"
SELECT COUNT(1)

FROM dbo.CAT_MotivoMovimientoSupervisor

WHERE MotivoMovimientoSupervisorId =
    @MotivoMovimientoSupervisorId

    AND Activo = 1;";

                int motivoValido =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlMotivo,
                            new
                            {
                                request.MotivoMovimientoSupervisorId
                            },
                            transaction,
                            cancellationToken: ct));

                if (motivoValido != 1)
                {
                    return Fallo(
                        400,
                        "El motivo indicado no existe o está inactivo.");
                }

                #endregion

                #region VALIDAR NUEVA ASIGNACION

                var nueva = request.NuevaAsignacion;

                if (requiereNuevaAsignacion && nueva != null)
                {
                    if (nueva.SupervisorEmpleadoId <= 0)
                    {
                        return Fallo(
                            400,
                            "SupervisorEmpleadoId es obligatorio.");
                    }

                    if (tipoMovimiento == "MODIFICACION" &&
                        nueva.SupervisorEmpleadoId !=
                            anterior.SupervisorEmpleadoId)
                    {
                        return Fallo(
                            400,
                            "Una modificación debe conservar al mismo supervisor.");
                    }

                    if (tipoMovimiento == "SUSTITUCION" &&
                        nueva.SupervisorEmpleadoId ==
                            anterior.SupervisorEmpleadoId)
                    {
                        return Fallo(
                            400,
                            "La sustitución requiere un supervisor diferente.");
                    }

                    if (nueva.FechaInicio == default ||
                        nueva.FechaInicio.Date <
                            fechaHoraEfectiva.Date.AddDays(-1) ||

                        nueva.FechaInicio.Date >=
                            DateTime.MaxValue.Date.AddDays(-1) ||

                        (
                            nueva.FechaFin.HasValue &&

                            (
                                nueva.FechaFin.Value.Date <
                                    nueva.FechaInicio.Date ||

                                nueva.FechaFin.Value.Date >=
                                    DateTime.MaxValue.Date.AddDays(-1)
                            )
                        ))
                    {
                        return Fallo(
                            400,
                            "La vigencia de la nueva asignación no es válida.");
                    }

                    if (nueva.HoraEntrada < TimeSpan.Zero ||
                        nueva.HoraEntrada >= TimeSpan.FromDays(1) ||
                        nueva.HoraSalida < TimeSpan.Zero ||
                        nueva.HoraSalida >= TimeSpan.FromDays(1) ||

                        nueva.HoraEntrada.Ticks %
                            TimeSpan.TicksPerSecond != 0 ||

                        nueva.HoraSalida.Ticks %
                            TimeSpan.TicksPerSecond != 0)
                    {
                        return Fallo(
                            400,
                            "Los horarios de la nueva asignación no son válidos.");
                    }

                    double inicio =
                        nueva.HoraEntrada.TotalSeconds;

                    double fin =
                        nueva.HoraSalida.TotalSeconds;

                    if (nueva.SalidaDiaSiguiente)
                    {
                        fin += 86400;
                    }

                    if (fin <= inicio ||
                        fin - inicio > 86400)
                    {
                        return Fallo(
                            400,
                            "La duración de la jornada debe ser mayor a cero y no exceder 24 horas.");
                    }

                    const string sqlElegibilidad = @"
SELECT COUNT(DISTINCT E.ID)

FROM dbo.DatosGeneralesEmpleado E

INNER JOIN CerberusConfig.dbo.AspNetUsers U
    ON U.NumeroUsuario COLLATE DATABASE_DEFAULT =
       E.UsuarioAsignado COLLATE DATABASE_DEFAULT

INNER JOIN CerberusConfig.dbo.Personas P
    ON P.AspNetUserId = U.Id

INNER JOIN CerberusConfig.dbo.PersonaRol PR
    ON PR.PersonaId = P.Id

INNER JOIN CerberusConfig.dbo.Roles R
    ON R.Id = PR.RolId

WHERE E.ID = @SupervisorEmpleadoId

    AND U.IsActive = 1

    AND P.Activo = 1

    AND R.Activo = 1

    AND UPPER(
        LTRIM(RTRIM(R.Nombre))
    ) COLLATE DATABASE_DEFAULT = N'SUPERVISOR';";

                    int elegible =
                        await conn.ExecuteScalarAsync<int>(
                            new CommandDefinition(
                                sqlElegibilidad,
                                new
                                {
                                    nueva.SupervisorEmpleadoId
                                },
                                transaction,
                                cancellationToken: ct));

                    if (elegible != 1)
                    {
                        return Fallo(
                            409,
                            "El supervisor de la nueva asignación no es elegible.");
                    }

                    string? errorExclusividad =
                        await ExclusividadOficinaFunctions
                            .ValidarAsignacionOperativaAsync(
                                conn,
                                transaction,
                                nueva.SupervisorEmpleadoId,
                                nueva.FechaInicio.Date,
                                nueva.FechaFin?.Date,
                                ct);

                    if (errorExclusividad != null)
                    {
                        return Fallo(
                            409,
                            "El supervisor no puede recibir esta asignación.",
                            errorExclusividad);
                    }
                }

                #endregion

                #region CAPTURAR ESTADO ANTERIOR

                const string sqlEstadoAnterior = @"
SELECT SS.*

FROM dbo.ServicioSupervisor SS

WHERE SS.ServicioSupervisorId =
    @ServicioSupervisorId

FOR JSON PATH,
    INCLUDE_NULL_VALUES,
    WITHOUT_ARRAY_WRAPPER;";

                string estadoAnteriorJson =
                    await conn.ExecuteScalarAsync<string>(
                        new CommandDefinition(
                            sqlEstadoAnterior,
                            new
                            {
                                request.ServicioSupervisorId
                            },
                            transaction,
                            cancellationToken: ct));

                #endregion

                #region CERRAR ASIGNACION ANTERIOR

                const string sqlCerrar = @"
UPDATE dbo.ServicioSupervisor

SET
    FechaHoraFinEfectiva =
        @FechaHoraEfectiva,

    UsuarioModificacion =
        @UsuarioModificacion,

    FechaModificacion =
        SYSDATETIME()

WHERE ServicioId = @ServicioId

    AND ServicioSupervisorId =
        @ServicioSupervisorId

    AND RowVersion = @RowVersion

    AND FechaHoraFinEfectiva IS NULL;";

                int asignacionesCerradas =
                    await conn.ExecuteAsync(
                        new CommandDefinition(
                            sqlCerrar,
                            new
                            {
                                request.ServicioId,

                                request.ServicioSupervisorId,

                                FechaHoraEfectiva =
                                    fechaHoraEfectiva,

                                UsuarioModificacion =
                                    numeroUsuario.Trim(),

                                RowVersion =
                                    rowVersion
                            },
                            transaction,
                            cancellationToken: ct));

                if (asignacionesCerradas != 1)
                {
                    return Fallo(
                        409,
                        "La asignación cambió durante la operación.");
                }

                #endregion

                #region INSERTAR NUEVA ASIGNACION

                long? nuevaAsignacionId = null;

                if (requiereNuevaAsignacion && nueva != null)
                {
                    const string sqlInsert = @"
INSERT INTO dbo.ServicioSupervisor
(
    ServicioId,
    SupervisorEmpleadoId,
    FechaInicio,
    FechaFin,
    HoraEntrada,
    HoraSalida,
    SalidaDiaSiguiente,
    FechaHoraInicioEfectiva,
    FechaHoraFinEfectiva,
    UsuarioAlta
)
OUTPUT INSERTED.ServicioSupervisorId
VALUES
(
    @ServicioId,
    @SupervisorEmpleadoId,
    @FechaInicio,
    @FechaFin,
    @HoraEntrada,
    @HoraSalida,
    @SalidaDiaSiguiente,
    @FechaHoraInicioEfectiva,
    NULL,
    @UsuarioAlta
);";

                    nuevaAsignacionId =
                        await conn.ExecuteScalarAsync<long>(
                            new CommandDefinition(
                                sqlInsert,
                                new
                                {
                                    request.ServicioId,

                                    nueva.SupervisorEmpleadoId,

                                    FechaInicio =
                                        nueva.FechaInicio.Date,

                                    FechaFin =
                                        nueva.FechaFin?.Date,

                                    nueva.HoraEntrada,

                                    nueva.HoraSalida,

                                    nueva.SalidaDiaSiguiente,

                                    FechaHoraInicioEfectiva =
                                        fechaHoraEfectiva,

                                    UsuarioAlta =
                                        numeroUsuario.Trim()
                                },
                                transaction,
                                cancellationToken: ct));

                    string? errorIntervalos =
                        await conn.QueryFirstOrDefaultAsync<string>(
                            new CommandDefinition(
                                "dbo.SP_ServicioSupervisor_ValidarAsignacion",
                                new
                                {
                                    ServicioSupervisorId =
                                        nuevaAsignacionId.Value
                                },
                                transaction,
                                commandType:
                                    System.Data.CommandType.StoredProcedure,
                                cancellationToken: ct));

                    if (!string.IsNullOrWhiteSpace(errorIntervalos))
                    {
                        return Fallo(
                            409,
                            "La nueva asignación no es válida.",
                            errorIntervalos);
                    }
                }

                #endregion

                #region CAPTURAR ESTADO POSTERIOR

                const string sqlEstadoPosterior = @"
SELECT SS.*

FROM dbo.ServicioSupervisor SS

WHERE SS.ServicioSupervisorId =
    @ServicioSupervisorAnteriorId

    OR SS.ServicioSupervisorId =
        @ServicioSupervisorNuevoId

ORDER BY SS.ServicioSupervisorId

FOR JSON PATH, INCLUDE_NULL_VALUES;";

                string estadoPosteriorJson =
                    await conn.ExecuteScalarAsync<string>(
                        new CommandDefinition(
                            sqlEstadoPosterior,
                            new
                            {
                                ServicioSupervisorAnteriorId =
                                    anterior.ServicioSupervisorId,

                                ServicioSupervisorNuevoId =
                                    nuevaAsignacionId
                            },
                            transaction,
                            cancellationToken: ct));

                #endregion

                #region REGISTRAR MOVIMIENTO INMUTABLE

                const string sqlMovimiento = @"
INSERT INTO dbo.ServicioSupervisorMovimiento
(
    ServicioId,
    ServicioSupervisorAnteriorId,
    ServicioSupervisorNuevoId,
    TipoMovimiento,
    MotivoMovimientoSupervisorId,
    Detalle,
    FechaHoraEfectiva,
    EstadoAnteriorJson,
    EstadoPosteriorJson,
    UsuarioAlta
)
OUTPUT INSERTED.ServicioSupervisorMovimientoId
VALUES
(
    @ServicioId,
    @ServicioSupervisorAnteriorId,
    @ServicioSupervisorNuevoId,
    @TipoMovimiento,
    @MotivoMovimientoSupervisorId,
    @Detalle,
    @FechaHoraEfectiva,
    @EstadoAnteriorJson,
    @EstadoPosteriorJson,
    @UsuarioAlta
);";

                long movimientoId =
                    await conn.ExecuteScalarAsync<long>(
                        new CommandDefinition(
                            sqlMovimiento,
                            new
                            {
                                request.ServicioId,

                                ServicioSupervisorAnteriorId =
                                    anterior.ServicioSupervisorId,

                                ServicioSupervisorNuevoId =
                                    nuevaAsignacionId,

                                TipoMovimiento =
                                    tipoMovimiento,

                                request.MotivoMovimientoSupervisorId,

                                Detalle =
                                    request.Detalle.Trim(),

                                FechaHoraEfectiva =
                                    fechaHoraEfectiva,

                                EstadoAnteriorJson =
                                    estadoAnteriorJson,

                                EstadoPosteriorJson =
                                    estadoPosteriorJson,

                                UsuarioAlta =
                                    numeroUsuario.Trim()
                            },
                            transaction,
                            cancellationToken: ct));

                #endregion

                #region RECUPERAR VERSIONES

                const string sqlRowVersion = @"
SELECT
    CONVERT(
        VARCHAR(18),
        CONVERT(BINARY(8), [RowVersion]),
        1
    )

FROM dbo.ServicioSupervisor

WHERE ServicioSupervisorId =
    @ServicioSupervisorId;";

                string versionAnterior =
                    await conn.ExecuteScalarAsync<string>(
                        new CommandDefinition(
                            sqlRowVersion,
                            new
                            {
                                ServicioSupervisorId =
                                    anterior.ServicioSupervisorId
                            },
                            transaction,
                            cancellationToken: ct));

                string? versionNueva = null;

                if (nuevaAsignacionId.HasValue)
                {
                    versionNueva =
                        await conn.ExecuteScalarAsync<string>(
                            new CommandDefinition(
                                sqlRowVersion,
                                new
                                {
                                    ServicioSupervisorId =
                                        nuevaAsignacionId.Value
                                },
                                transaction,
                                cancellationToken: ct));
                }

                #endregion

                #region COMMIT

                transaction.Commit();

                #endregion

                #region RESPONSE

                response.isSuccess = true;
                response.code = 200;
                response.message =
                    "Movimiento de supervisor registrado correctamente.";

                response.desc = null;

                response.data =
                    new MovimientoServicioSupervisorResponse
                    {
                        ServicioSupervisorMovimientoId =
                            movimientoId,

                        ServicioId =
                            request.ServicioId,

                        ServicioSupervisorAnteriorId =
                            anterior.ServicioSupervisorId,

                        ServicioSupervisorNuevoId =
                            nuevaAsignacionId,

                        TipoMovimiento =
                            tipoMovimiento,

                        FechaHoraEfectiva =
                            fechaHoraEfectiva,

                        RowVersionAnterior =
                            versionAnterior,

                        RowVersionNueva =
                            versionNueva
                    };

                return response;

                #endregion
            }
            catch (SqlException ex)
                when (ex.Number == 2601 ||
                      ex.Number == 2627)
            {
                return Fallo(
                    409,
                    "Existe una asignación que impide registrar el movimiento.");
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException ex)
            {
                return Fallo(
                    500,
                    "Error SQL al registrar el movimiento del supervisor.",
                    ex.Message);
            }
            catch (Exception ex)
            {
                return Fallo(
                    500,
                    "Error al registrar el movimiento del supervisor.",
                    ex.Message);
            }
        }

        #endregion

        #region OBTENER CONFIGURACION SUPERVISION

        public async Task<ResponseModel<ConfiguracionSupervisionResponse>>
            ObtenerConfiguracionSupervisionAsync(
                ConfiguracionSupervisionRequest request,
                CancellationToken ct)
        {
            var response =
                new ResponseModel<ConfiguracionSupervisionResponse>();

            if (request == null ||
                request.ServicioId <= 0)
            {
                response.isSuccess = false;
                response.code = 400;
                response.message =
                    "ServicioId es obligatorio.";
                response.data = null;

                return response;
            }

            if (request.FechaConsulta.HasValue &&
                (
                    request.FechaConsulta.Value.Date ==
                        DateTime.MinValue.Date ||

                    request.FechaConsulta.Value.Date ==
                        DateTime.MaxValue.Date
                ))
            {
                response.isSuccess = false;
                response.code = 400;
                response.message =
                    "La fecha de consulta no es válida.";
                response.data = null;

                return response;
            }

            try
            {
                using var conn =
                    new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                using var transaction =
                    conn.BeginTransaction(
                        System.Data.IsolationLevel.Serializable);

                #region VALIDAR SERVICIO

                const string sqlServicio = @"
SELECT COUNT(1)

FROM dbo.Servicio

WHERE ServicioId = @ServicioId;";

                int existeServicio =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlServicio,
                            new
                            {
                                request.ServicioId
                            },
                            transaction,
                            cancellationToken: ct));

                if (existeServicio != 1)
                {
                    response.isSuccess = false;
                    response.code = 404;
                    response.message =
                        "El servicio indicado no existe.";
                    response.data = null;

                    return response;
                }

                #endregion

                #region FECHA CONSULTA

                DateTime fechaConsulta;

                if (request.FechaConsulta.HasValue)
                {
                    fechaConsulta =
                        request.FechaConsulta.Value.Date;
                }
                else
                {
                    fechaConsulta =
                        await conn.ExecuteScalarAsync<DateTime>(
                            new CommandDefinition(
                                "SELECT CONVERT(DATE, SYSDATETIME());",
                                transaction: transaction,
                                cancellationToken: ct));
                }

                #endregion

                #region CONSULTAR CONFIGURACION

                const string sql = @"
/* =====================================================
   1. ASIGNACIONES
   ===================================================== */

;WITH AsignacionesEfectivas AS
(
    SELECT DISTINCT
        J.ServicioSupervisorId

    FROM dbo.FN_Servicio_SupervisionJornadas
    (
        @ServicioId,
        NULL,
        @FechaConsulta
    ) J
)
SELECT
    SS.ServicioSupervisorId,

    SS.ServicioId,

    SS.SupervisorEmpleadoId,

    E.UsuarioAsignado AS NumeroUsuario,

    CONCAT_WS(
        N' ',

        NULLIF(
            LTRIM(RTRIM(E.Nombres)),
            N''
        ) COLLATE DATABASE_DEFAULT,

        NULLIF(
            LTRIM(RTRIM(E.ApellidoPaterno)),
            N''
        ) COLLATE DATABASE_DEFAULT,

        NULLIF(
            LTRIM(RTRIM(E.ApellidoMaterno)),
            N''
        ) COLLATE DATABASE_DEFAULT

    ) COLLATE DATABASE_DEFAULT AS NombreSupervisor,

    SS.FechaInicio,

    SS.FechaFin,

    SS.HoraEntrada,

    SS.HoraSalida,

    SS.SalidaDiaSiguiente,

    SS.FechaHoraInicioEfectiva,

    SS.FechaHoraFinEfectiva,

    CONVERT(
        BIT,

        CASE
            WHEN AE.ServicioSupervisorId IS NOT NULL
                THEN 1

            ELSE 0
        END

    ) AS TieneIntervalosDia,

    MC.TipoMovimiento AS TipoMovimientoCierre,

    CONVERT(
        VARCHAR(18),
        CONVERT(BINARY(8), SS.[RowVersion]),
        1
    ) AS RowVersion,

    SS.UsuarioAlta,

    SS.FechaAlta,

    SS.UsuarioModificacion,

    SS.FechaModificacion

FROM dbo.ServicioSupervisor SS

LEFT JOIN dbo.DatosGeneralesEmpleado E
    ON E.ID = SS.SupervisorEmpleadoId

LEFT JOIN AsignacionesEfectivas AE
    ON AE.ServicioSupervisorId =
        SS.ServicioSupervisorId

OUTER APPLY
(
    SELECT TOP (1)
        M.TipoMovimiento

    FROM dbo.ServicioSupervisorMovimiento M

    WHERE M.ServicioSupervisorAnteriorId =
        SS.ServicioSupervisorId

    ORDER BY
        M.FechaAlta DESC,

        M.ServicioSupervisorMovimientoId DESC

) MC

WHERE SS.ServicioId = @ServicioId

    AND
    (
        @IncluirHistorial = 1

        OR AE.ServicioSupervisorId IS NOT NULL
    )

ORDER BY
    SS.FechaInicio,
    SS.HoraEntrada,
    SS.ServicioSupervisorId;


/* =====================================================
   2. INTERVALOS EFECTIVOS
   ===================================================== */

SELECT
    J.ServicioSupervisorId,

    J.ServicioId,

    J.SupervisorEmpleadoId,

    J.FechaOperativa,

    J.InicioOriginal,

    J.FinOriginal,

    J.InicioJornada,

    J.FinJornada,

    J.InicioEfectivo,

    J.FinEfectivo,

    J.DuracionEfectivaSegundos,

    J.ProvieneDiaAnterior

FROM dbo.FN_Servicio_SupervisionJornadas
(
    @ServicioId,
    NULL,
    @FechaConsulta
) J

ORDER BY
    J.InicioEfectivo,
    J.ServicioSupervisorId;


/* =====================================================
   3. CATALOGO DE MOTIVOS ACTIVOS
   ===================================================== */

SELECT
    MotivoMovimientoSupervisorId,

    Clave,

    Nombre,

    Descripcion

FROM dbo.CAT_MotivoMovimientoSupervisor

WHERE Activo = 1

ORDER BY
    Nombre,
    MotivoMovimientoSupervisorId;


/* =====================================================
   4. HISTORIAL DE MOVIMIENTOS
   ===================================================== */

SELECT
    M.ServicioSupervisorMovimientoId,

    M.ServicioId,

    M.ServicioSupervisorAnteriorId,

    M.ServicioSupervisorNuevoId,

    M.TipoMovimiento,

    M.MotivoMovimientoSupervisorId,

    C.Nombre AS MotivoNombre,

    M.Detalle,

    M.FechaHoraEfectiva,

    M.EstadoAnteriorJson,

    M.EstadoPosteriorJson,

    M.UsuarioAlta,

    M.FechaAlta

FROM dbo.ServicioSupervisorMovimiento M

LEFT JOIN dbo.CAT_MotivoMovimientoSupervisor C
    ON C.MotivoMovimientoSupervisorId =
        M.MotivoMovimientoSupervisorId

WHERE M.ServicioId = @ServicioId

    AND @IncluirHistorial = 1

ORDER BY
    M.FechaAlta,
    M.ServicioSupervisorMovimientoId;";

                ConfiguracionSupervisionResponse resultado =
                    new ConfiguracionSupervisionResponse
                    {
                        ServicioId =
                            request.ServicioId,

                        FechaConsultaEfectiva =
                            fechaConsulta,

                        IncluirHistorial =
                            request.IncluirHistorial
                    };

                using (
                    var grid =
                        await conn.QueryMultipleAsync(
                            new CommandDefinition(
                                sql,
                                new
                                {
                                    request.ServicioId,

                                    FechaConsulta =
                                        fechaConsulta,

                                    request.IncluirHistorial
                                },
                                transaction,
                                cancellationToken: ct)))
                {
                    resultado.Asignaciones =
                        (
                            await grid.ReadAsync<
                                ConfiguracionAsignacionSupervisorDto>()
                        ).ToList();

                    resultado.IntervalosEfectivos =
                        (
                            await grid.ReadAsync<
                                IntervaloEfectivoSupervisorDto>()
                        ).ToList();

                    resultado.Motivos =
                        (
                            await grid.ReadAsync<
                                MotivoMovimientoSupervisorDto>()
                        ).ToList();

                    resultado.Movimientos =
                        (
                            await grid.ReadAsync<
                                HistorialMovimientoSupervisorDto>()
                        ).ToList();
                }

                #endregion

                #region COMMIT

                transaction.Commit();

                #endregion

                #region RESPONSE

                response.isSuccess = true;
                response.code = 200;

                response.message =
                    "Configuración de supervisión obtenida correctamente.";

                response.desc = null;

                response.data =
                    resultado;

                return response;

                #endregion
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException ex)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error SQL al obtener la configuración de supervisión.";

                response.desc = ex.Message;
                response.data = null;

                return response;
            }
            catch (Exception ex)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error al obtener la configuración de supervisión.";

                response.desc = ex.Message;
                response.data = null;

                return response;
            }
        }

        #endregion

    }
}