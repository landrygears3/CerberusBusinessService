using CerberusBusinessService.Models.DTO;
using CerberusBusinessService.Models.DTO.Asistencias;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CerberusBusinessService.Functions.Asistencias
{
    public class AsistenciaCheckInFunctions
    {
        #region CONSTANTES

        private const int MINUTOS_TOLERANCIA_RETARDO = 10;
        private const int ESTATUS_EN_TURNO = 1;
        private const int ESTATUS_CANCELADA = 4;

        private const string ORIGEN_EMPLEADO = "EMPLEADO";
        private const string ORIGEN_SUPERVISOR = "SUPERVISOR";
        private const string ORIGEN_OFICINA = "OFICINA";

        #endregion

        #region PROPIEDADES

        private readonly string _csCerberus;

        private readonly AsistenciasFunctions
            _asistenciasFunctions;

        #endregion

        #region CONSTRUCTOR

        public AsistenciaCheckInFunctions(
            IConfiguration config,
            AsistenciasFunctions asistenciasFunctions)
        {
            _csCerberus =
                config.GetConnectionString(
                    "DefaultConnection")
                ?? throw new InvalidOperationException(
                    "No existe la cadena DefaultConnection.");

            _asistenciasFunctions =
                asistenciasFunctions;
        }

        #endregion

        #region PROCESAR CHECK-IN

        public async Task<ResponseModel<CheckInResponse>>
            ProcesarCheckInAsync(
                CheckInRequest data,
                string numeroUsuario,
                string authorization,
                CancellationToken ct)
        {
            ResponseModel<CheckInResponse> response =
                new ResponseModel<CheckInResponse>();

            #region VALIDACIONES

            if (string.IsNullOrWhiteSpace(
                numeroUsuario))
            {
                response.isSuccess = false;
                response.code = 401;
                response.message =
                    "No fue posible identificar al empleado.";
                response.desc = null;
                response.data = null;

                return response;
            }

            if (data == null)
            {
                response.isSuccess = false;
                response.code = 400;
                response.message =
                    "El request es obligatorio.";
                response.desc = null;
                response.data = null;

                return response;
            }

            string? errorGeolocalizacion =
                ValidarGeolocalizacion(
                    data.Latitud,
                    data.Longitud);

            if (errorGeolocalizacion != null)
            {
                response.isSuccess = false;
                response.code = 400;
                response.message =
                    errorGeolocalizacion;
                response.desc = null;
                response.data = null;

                return response;
            }

            #endregion

            try
            {
                using var conn =
                    new SqlConnection(
                        _csCerberus);

                await conn.OpenAsync(ct);

                #region FECHA SERVIDOR

                DateTime fechaHoraActual =
                    await ObtenerFechaServidorAsync(
                        conn,
                        ct);

                #endregion

                #region EMPLEADO

                EmpleadoAsistenciaDto? empleado =
                    await ObtenerEmpleadoAsync(
                        conn,
                        numeroUsuario,
                        ct);

                if (empleado == null)
                {
                    response.isSuccess = false;
                    response.code = 404;
                    response.message =
                        "No existe un empleado relacionado con el usuario autenticado.";
                    response.desc = null;
                    response.data = null;

                    return response;
                }

                #endregion

                #region OBTENER TURNOS CANDIDATOS

                List<TurnoCheckInDto> turnos = new List<TurnoCheckInDto>();

                TurnoCheckInDto? turnoSupervisor =
                    await ObtenerTurnoSupervisorAsync(
                        conn,
                        empleado.EmpleadoId,
                        fechaHoraActual,
                        ct);

                if (turnoSupervisor != null)
                {
                    turnos.Add(turnoSupervisor);
                }

                TurnoCheckInDto? turnoEmpleado =
                    await ObtenerTurnoEmpleadoAsync(
                        conn,
                        empleado.EmpleadoId,
                        fechaHoraActual,
                        ct);

                if (turnoEmpleado != null)
                {
                    turnos.Add(turnoEmpleado);
                }

                TurnoCheckInDto? turnoOficina =
                    await ObtenerTurnoOficinaAsync(
                        conn,
                        numeroUsuario.Trim(),
                        fechaHoraActual,
                        ct);

                if (turnoOficina != null)
                {
                    if (turnoEmpleado != null || turnoSupervisor != null)
                    {
                        response.isSuccess = false;
                        response.code = 409;
                        response.message =
                            "El empleado tiene un horario de oficina y una asignación operativa incompatibles.";
                        response.desc = null;
                        response.data = null;
                        return response;
                    }

                    turnos.Add(turnoOficina);
                }

                #endregion

                #region SIN TURNO

                if (turnos.Count == 0)
                {
                    response.isSuccess = false;
                    response.code = 404;
                    response.message =
                        "El empleado no tiene un turno disponible para realizar Check-In.";
                    response.desc = null;
                    response.data = null;

                    return response;
                }

                #endregion

                #region SELECCIONAR TURNO

                var candidatosOrdenados =
                    turnos
                        .Select(x => new
                        {
                            Turno = x,

                            DistanciaSegundos =
                                Math.Abs(
                                    (
                                        fechaHoraActual -
                                        x.EntradaProgramada
                                    ).TotalSeconds)
                        })
                        .OrderByDescending(x =>
                            x.Turno.EsActivo)
                        .ThenBy(x =>
                            x.DistanciaSegundos)
                        .ToList();

                var primero =
                    candidatosOrdenados[0];

                if (candidatosOrdenados.Count > 1)
                {
                    var segundo =
                        candidatosOrdenados[1];

                    bool mismaPrioridad =
                        primero.Turno.EsActivo ==
                        segundo.Turno.EsActivo;

                    bool mismaDistancia =
                        Math.Abs(
                            primero.DistanciaSegundos -
                            segundo.DistanciaSegundos
                        ) < 1;

                    bool distintoOrigen =
                        !string.Equals(
                            primero.Turno.TipoOrigen,
                            segundo.Turno.TipoOrigen,
                            StringComparison.OrdinalIgnoreCase);

                    if (mismaPrioridad &&
                        mismaDistancia &&
                        distintoOrigen)
                    {
                        response.isSuccess = false;
                        response.code = 409;
                        response.message =
                            "El empleado tiene más de una asignación compatible con el horario actual.";
                        response.desc =
                            "No es posible determinar automáticamente qué asignación debe utilizarse para el Check-In.";
                        response.data = null;

                        return response;
                    }
                }

                TurnoCheckInDto turnoSeleccionado =
                    primero.Turno;

                #endregion

                #region DISPATCHER

                if (string.Equals(
                    turnoSeleccionado.TipoOrigen,
                    ORIGEN_EMPLEADO,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return await _asistenciasFunctions.ProcesarCheckIn(
                        data,
                        numeroUsuario,
                        authorization,
                        ct);
                }

                if (string.Equals(
                    turnoSeleccionado.TipoOrigen,
                    ORIGEN_OFICINA,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return await ProcesarCheckInOficinaAsync(
                        conn,
                        data,
                        turnoSeleccionado,
                        numeroUsuario.Trim(),
                        fechaHoraActual,
                        ct);
                }

                // Sin modificaciones en el flujo de supervisores.
                return await ProcesarCheckInSimpleAsync(
                    conn,
                    data,
                    turnoSeleccionado,
                    numeroUsuario.Trim(),
                    fechaHoraActual,
                    ct);

                #endregion
            }
            catch (SqlException ex)
            {
                response.isSuccess = false;
                response.code = 500;
                response.message =
                    "Error SQL al procesar el Check-In.";
                response.desc =
                    ex.Message;
                response.data = null;

                return response;
            }
            catch (Exception ex)
            {
                response.isSuccess = false;
                response.code = 500;
                response.message =
                    "Error al procesar el Check-In.";
                response.desc =
                    ex.Message;
                response.data = null;

                return response;
            }
        }

        #endregion

        #region CHECK-IN SIMPLE

        private async Task<ResponseModel<CheckInResponse>>
            ProcesarCheckInSimpleAsync(
                SqlConnection conn,
                CheckInRequest data,
                TurnoCheckInDto turno,
                string numeroUsuario,
                DateTime fechaHoraActual,
                CancellationToken ct)
        {
            var response =
                new ResponseModel<CheckInResponse>();

            #region VALIDAR ORIGEN DEL TURNO

            if (!turno.ServicioId.HasValue ||
                !turno.ServicioSupervisorId.HasValue ||
                turno.ServicioEmpleadoId.HasValue ||
                turno.HorarioOficinaId.HasValue)
            {
                response.isSuccess = false;
                response.code = 409;
                response.message =
                    "El turno no corresponde a una asignación de supervisión.";

                return response;
            }

            #endregion

            using var transaction =
                conn.BeginTransaction(
                    System.Data.IsolationLevel.Serializable);

            try
            {
                #region BLOQUEAR SERVICIO

                const string sqlBloquearServicio = @"
SELECT COUNT(1)
FROM dbo.Servicio WITH (UPDLOCK, HOLDLOCK)
WHERE ServicioId = @ServicioId
  AND Estatus = 1;";

                int servicioValido =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlBloquearServicio,
                            new
                            {
                                turno.ServicioId
                            },
                            transaction,
                            cancellationToken: ct));

                if (servicioValido != 1)
                {
                    transaction.Rollback();

                    response.isSuccess = false;
                    response.code = 409;
                    response.message =
                        "El servicio ya no se encuentra activo.";

                    return response;
                }

                #endregion

                #region FECHA EFECTIVA DEL SERVIDOR

                fechaHoraActual =
                    await conn.ExecuteScalarAsync<DateTime>(
                        new CommandDefinition(
                            "SELECT SYSDATETIME();",
                            transaction: transaction,
                            cancellationToken: ct));

                #endregion

                #region REVALIDAR ASIGNACION EFECTIVA

                const string sqlAsignacion = @"
SELECT COUNT(1)
FROM dbo.ServicioSupervisor SS
    WITH (UPDLOCK, HOLDLOCK)

INNER JOIN dbo.DatosGeneralesEmpleado E
    ON E.ID = SS.SupervisorEmpleadoId

CROSS APPLY dbo.FN_Servicio_SupervisionJornadas
(
    SS.ServicioId,
    SS.SupervisorEmpleadoId,
    CONVERT(DATE, @FechaHoraActual)
) J

WHERE SS.ServicioSupervisorId =
      @ServicioSupervisorId

  AND SS.ServicioId =
      @ServicioId

  AND LTRIM(RTRIM(E.UsuarioAsignado)) =
      @NumeroUsuario

  AND J.ServicioSupervisorId =
      SS.ServicioSupervisorId

  AND J.FechaOperativa =
      @FechaTurno

  AND J.InicioJornada =
      @EntradaProgramada

  AND J.FinJornada =
      @SalidaProgramada

  AND
  (
      (
          J.InicioJornada <= @FechaHoraActual
          AND J.FinJornada > @FechaHoraActual
      )
      OR
      (
          J.FechaOperativa =
              CONVERT(DATE, @FechaHoraActual)

          AND J.InicioJornada > @FechaHoraActual
      )
  );";

                int asignacionValida =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlAsignacion,
                            new
                            {
                                turno.ServicioSupervisorId,
                                turno.ServicioId,

                                NumeroUsuario =
                                    numeroUsuario,

                                FechaTurno =
                                    turno.FechaTurno.Date,

                                turno.EntradaProgramada,

                                turno.SalidaProgramada,

                                FechaHoraActual =
                                    fechaHoraActual
                            },
                            transaction,
                            cancellationToken: ct));

                if (asignacionValida != 1)
                {
                    transaction.Rollback();

                    response.isSuccess = false;
                    response.code = 409;
                    response.message =
                        "La asignación de supervisión ya no corresponde a la jornada seleccionada.";

                    response.desc =
                        "La programación pudo haber sido modificada. Vuelva a intentar el Check-In.";

                    return response;
                }

                #endregion

                #region CALCULAR HORA CHECK-IN

                var controlHora =
                    CalcularHoraCheckIn(
                        turno.EntradaProgramada,
                        fechaHoraActual);

                #endregion

                #region VALIDAR DUPLICADOS

                const string sqlDuplicado = @"
SELECT COUNT(1)
FROM dbo.Asistencia A
    WITH (UPDLOCK, HOLDLOCK)

WHERE A.NumeroEmpleadoEntrante =
      @NumeroEmpleadoEntrante

  AND A.Estatus <>
      @EstatusCancelada

  AND
  (
      -- Misma asignacion y jornada.
      (
          A.ServicioSupervisorId =
              @ServicioSupervisorId

          AND A.FechaTurno =
              @FechaTurno
      )

      OR

      -- Jornadas de supervision empalmadas,
      -- independientemente del servicio asignado.
      (
          A.ServicioSupervisorId IS NOT NULL

          AND A.FechaHoraEntradaProgramada <
              @SalidaProgramada

          AND A.FechaHoraSalidaProgramada >
              @EntradaProgramada
      )

      OR

      -- Cualquier asistencia en turno sin cerrar.
      (
          A.Estatus =
              @EstatusEnTurno

          AND A.FechaHoraCheckOut IS NULL
      )
  );";

                int duplicados =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlDuplicado,
                            new
                            {
                                NumeroEmpleadoEntrante =
                                    numeroUsuario,

                                FechaTurno =
                                    turno.FechaTurno.Date,

                                EstatusCancelada =
                                    ESTATUS_CANCELADA,

                                EstatusEnTurno =
                                    ESTATUS_EN_TURNO,

                                turno.ServicioSupervisorId,

                                turno.EntradaProgramada,

                                turno.SalidaProgramada
                            },
                            transaction,
                            cancellationToken: ct));

                if (duplicados > 0)
                {
                    transaction.Rollback();

                    response.isSuccess = false;
                    response.code = 409;
                    response.message =
                        "El empleado ya tiene una asistencia registrada para esta jornada o una asistencia en turno sin cerrar.";

                    return response;
                }

                #endregion

                #region INSERTAR ASISTENCIA

                const string sqlInsert = @"
INSERT INTO dbo.Asistencia
(
    ServicioId,
    ServicioEmpleadoId,
    ServicioSupervisorId,
    NumeroEmpleadoEntrante,
    NumeroEmpleadoSaliente,
    FechaTurno,
    FechaHoraEntradaProgramada,
    FechaHoraSalidaProgramada,
    FechaHoraCheckIn,
    FechaHoraCheckOut,
    EsRetardo,
    MinutosRetardo,
    Geolocalizacion,
    Estatus,
    FechaRegistro,
    UsuarioRegistro
)
OUTPUT INSERTED.AsistenciaId
VALUES
(
    @ServicioId,
    NULL,
    @ServicioSupervisorId,
    @NumeroEmpleadoEntrante,
    NULL,
    @FechaTurno,
    @FechaHoraEntradaProgramada,
    @FechaHoraSalidaProgramada,
    @FechaHoraCheckIn,
    NULL,
    @EsRetardo,
    @MinutosRetardo,
    geography::Point(
        @Latitud,
        @Longitud,
        4326
    ),
    @Estatus,
    @FechaRegistro,
    @UsuarioRegistro
);";

                long asistenciaId =
                    await conn.ExecuteScalarAsync<long>(
                        new CommandDefinition(
                            sqlInsert,
                            new
                            {
                                turno.ServicioId,

                                turno.ServicioSupervisorId,

                                NumeroEmpleadoEntrante =
                                    numeroUsuario,

                                FechaTurno =
                                    turno.FechaTurno.Date,

                                FechaHoraEntradaProgramada =
                                    turno.EntradaProgramada,

                                FechaHoraSalidaProgramada =
                                    turno.SalidaProgramada,

                                FechaHoraCheckIn =
                                    controlHora.FechaHoraCheckIn,

                                EsRetardo =
                                    controlHora.EsRetardo,

                                MinutosRetardo =
                                    controlHora.MinutosRetardo,

                                Latitud =
                                    data.Latitud!.Value,

                                Longitud =
                                    data.Longitud!.Value,

                                Estatus =
                                    ESTATUS_EN_TURNO,

                                FechaRegistro =
                                    fechaHoraActual,

                                UsuarioRegistro =
                                    numeroUsuario
                            },
                            transaction,
                            cancellationToken: ct));

                #endregion

                #region INCIDENCIA RETARDO

                long? incidenciaRetardoId =
                    null;

                if (controlHora.EsRetardo &&
                    controlHora.MinutosRetardo.HasValue)
                {
                    incidenciaRetardoId =
                        await RegistrarIncidenciaRetardoAsync(
                            conn,
                            transaction,
                            asistenciaId,
                            turno.ServicioId,
                            numeroUsuario,
                            fechaHoraActual,
                            controlHora.MinutosRetardo.Value,
                            ct);
                }

                #endregion

                #region COMMIT

                transaction.Commit();

                #endregion

                #region RESPUESTA

                response.isSuccess = true;
                response.code = 200;
                response.message =
                    "Check-In registrado correctamente.";

                response.desc =
                    "Check-In de supervisor registrado correctamente.";

                response.data =
                    new CheckInResponse
                    {
                        AsistenciaId =
                            asistenciaId,

                        ServicioEmpleadoId =
                            null,

                        ServicioSupervisorId =
                            turno.ServicioSupervisorId,

                        ServicioId =
                            turno.ServicioId,

                        NumeroEmpleadoEntrante =
                            numeroUsuario,

                        NumeroEmpleadoSaliente =
                            null,

                        FechaTurno =
                            turno.FechaTurno.Date,

                        FechaHoraEntradaProgramada =
                            turno.EntradaProgramada,

                        FechaHoraSalidaProgramada =
                            turno.SalidaProgramada,

                        FechaHoraCheckIn =
                            controlHora.FechaHoraCheckIn,

                        EsRetardo =
                            controlHora.EsRetardo,

                        MinutosRetardo =
                            controlHora.MinutosRetardo,

                        IncidenciaRetardoId =
                            incidenciaRetardoId,

                        Estatus =
                            ESTATUS_EN_TURNO,

                        EstatusDescripcion =
                            "En turno"
                    };

                return response;

                #endregion
            }
            catch
            {
                try
                {
                    transaction.Rollback();
                }
                catch
                {
                }

                throw;
            }
        }

        #endregion

        #region TURNO EMPLEADO

        private async Task<TurnoCheckInDto?>
            ObtenerTurnoEmpleadoAsync(
                SqlConnection conn,
                int empleadoId,
                DateTime fechaHoraActual,
                CancellationToken ct)
        {
            DateTime hoy =
                fechaHoraActual.Date;

            DateTime ayer =
                hoy.AddDays(-1);

            const string sql = @"
SELECT
    ServicioEmpleadoId,
    ServicioId,
    EmpleadoId,
    TipoAsignacionServicioId,
    EmpleadoCubiertoId,
    FechaInicio,
    FechaFin,
    HoraEntrada,
    HoraSalida,
    SalidaDiaSiguiente
FROM dbo.ServicioEmpleado
WHERE EmpleadoId = @EmpleadoId
  AND FechaInicio <= @Hoy
  AND
  (
      FechaFin IS NULL
      OR FechaFin >= @Ayer
  )
ORDER BY
    FechaInicio DESC,
    ServicioEmpleadoId DESC;";

            IEnumerable<ServicioEmpleadoCheckInDto> result =
                await conn.QueryAsync<
                    ServicioEmpleadoCheckInDto>(
                    new CommandDefinition(
                        sql,
                        new
                        {
                            EmpleadoId =
                                empleadoId,

                            Hoy =
                                hoy,

                            Ayer =
                                ayer
                        },
                        cancellationToken: ct));

            List<ServicioEmpleadoCheckInDto> asignaciones =
                result.ToList();

            #region TURNO ACTIVO

            var activos =
                new List<(
                    ServicioEmpleadoCheckInDto Asignacion,
                    DateTime FechaTurno,
                    DateTime Entrada,
                    DateTime Salida)>();

            foreach (
                ServicioEmpleadoCheckInDto asignacion
                in asignaciones)
            {
                DateTime[] fechas =
                {
                    ayer,
                    hoy
                };

                foreach (DateTime fecha
                    in fechas)
                {
                    if (!FechaDentroDeAsignacion(
                        fecha,
                        asignacion))
                    {
                        continue;
                    }

                    DateTime entrada =
                        fecha.Date.Add(
                            asignacion.HoraEntrada);

                    DateTime salida =
                        fecha.Date.Add(
                            asignacion.HoraSalida);

                    if (asignacion.SalidaDiaSiguiente)
                    {
                        salida =
                            salida.AddDays(1);
                    }

                    if (salida <= entrada)
                    {
                        continue;
                    }

                    if (fechaHoraActual >= entrada &&
                        fechaHoraActual <= salida)
                    {
                        activos.Add(
                            (
                                asignacion,
                                fecha.Date,
                                entrada,
                                salida
                            ));
                    }
                }
            }

            if (activos.Count > 0)
            {
                var turnoActivo =
                    activos
                        .OrderByDescending(x =>
                            x.Entrada)
                        .First();

                return new TurnoCheckInDto
                {
                    TipoOrigen =
                        ORIGEN_EMPLEADO,

                    ServicioId =
                        turnoActivo
                            .Asignacion
                            .ServicioId,

                    ServicioEmpleadoId =
                        turnoActivo
                            .Asignacion
                            .ServicioEmpleadoId,

                    FechaTurno =
                        turnoActivo.FechaTurno,

                    EntradaProgramada =
                        turnoActivo.Entrada,

                    SalidaProgramada =
                        turnoActivo.Salida,

                    EsActivo =
                        true
                };
            }

            #endregion

            #region PROXIMO TURNO

            var proximos =
                new List<(
                    ServicioEmpleadoCheckInDto Asignacion,
                    DateTime FechaTurno,
                    DateTime Entrada,
                    DateTime Salida)>();

            foreach (
                ServicioEmpleadoCheckInDto asignacion
                in asignaciones)
            {
                if (!FechaDentroDeAsignacion(
                    hoy,
                    asignacion))
                {
                    continue;
                }

                DateTime entrada =
                    hoy.Add(
                        asignacion.HoraEntrada);

                DateTime salida =
                    hoy.Add(
                        asignacion.HoraSalida);

                if (asignacion.SalidaDiaSiguiente)
                {
                    salida =
                        salida.AddDays(1);
                }

                if (salida <= entrada)
                {
                    continue;
                }

                if (entrada > fechaHoraActual)
                {
                    proximos.Add(
                        (
                            asignacion,
                            hoy,
                            entrada,
                            salida
                        ));
                }
            }

            if (proximos.Count == 0)
            {
                return null;
            }

            var proximo =
                proximos
                    .OrderBy(x =>
                        x.Entrada)
                    .First();

            return new TurnoCheckInDto
            {
                TipoOrigen =
                    ORIGEN_EMPLEADO,

                ServicioId =
                    proximo.Asignacion.ServicioId,

                ServicioEmpleadoId =
                    proximo.Asignacion.ServicioEmpleadoId,

                FechaTurno =
                    proximo.FechaTurno,

                EntradaProgramada =
                    proximo.Entrada,

                SalidaProgramada =
                    proximo.Salida,

                EsActivo =
                    false
            };

            #endregion
        }

        #endregion

        #region TURNO SUPERVISOR

        private async Task<TurnoCheckInDto?>
            ObtenerTurnoSupervisorAsync(
                SqlConnection conn,
                int empleadoId,
                DateTime fechaHoraActual,
                CancellationToken ct)
        {
            const string sql = @"
SELECT TOP (1)

    @TipoOrigen AS TipoOrigen,

    J.ServicioId,

    J.ServicioSupervisorId,

    J.FechaOperativa AS FechaTurno,

    J.InicioJornada AS EntradaProgramada,

    J.FinJornada AS SalidaProgramada,

    CONVERT(
        BIT,
        CASE
            WHEN J.InicioJornada <= @FechaHoraActual

                AND J.FinJornada > @FechaHoraActual

                THEN 1

            ELSE 0
        END
    ) AS EsActivo

FROM dbo.FN_Servicio_SupervisionJornadas
(
    NULL,
    @EmpleadoId,
    @FechaConsulta
) J

WHERE
    J.FinJornada > J.InicioJornada

    AND
    (
        (
            J.InicioJornada <= @FechaHoraActual

            AND J.FinJornada > @FechaHoraActual
        )

        OR

        (
            J.FechaOperativa = @FechaConsulta

            AND J.InicioJornada > @FechaHoraActual
        )
    )

ORDER BY

    CASE
        WHEN J.InicioJornada <= @FechaHoraActual

            AND J.FinJornada > @FechaHoraActual

            THEN 0

        ELSE 1
    END,

    ABS(
        DATEDIFF_BIG(
            SECOND,
            J.InicioJornada,
            @FechaHoraActual
        )
    ),

    J.ServicioId,

    J.ServicioSupervisorId;";

            return await conn.QueryFirstOrDefaultAsync<TurnoCheckInDto>(
                new CommandDefinition(
                    sql,
                    new
                    {
                        EmpleadoId =
                            empleadoId,

                        FechaConsulta =
                            fechaHoraActual.Date,

                        FechaHoraActual =
                            fechaHoraActual,

                        TipoOrigen =
                            ORIGEN_SUPERVISOR
                    },
                    cancellationToken: ct));
        }

        #endregion

        #region EMPLEADO

        private async Task<EmpleadoAsistenciaDto?>
            ObtenerEmpleadoAsync(
                SqlConnection conn,
                string numeroUsuario,
                CancellationToken ct)
        {
            const string sql = @"
SELECT TOP (1)
    ID AS EmpleadoId,
    UsuarioAsignado AS NumeroUsuario
FROM dbo.DatosGeneralesEmpleado
WHERE LTRIM(RTRIM(UsuarioAsignado)) =
      @NumeroUsuario;";

            return await conn
                .QueryFirstOrDefaultAsync<
                    EmpleadoAsistenciaDto>(
                    new CommandDefinition(
                        sql,
                        new
                        {
                            NumeroUsuario =
                                numeroUsuario.Trim()
                        },
                        cancellationToken: ct));
        }

        #endregion

        #region INCIDENCIA RETARDO

        private async Task<long>
            RegistrarIncidenciaRetardoAsync(
                SqlConnection conn,
                SqlTransaction transaction,
                long asistenciaId,
                int? servicioId,
                string numeroUsuario,
                DateTime fechaHoraActual,
                int minutosRetardo,
                CancellationToken ct)
        {
            const string sqlTipo = @"
SELECT TOP (1)
    TipoIncidenciaId,
    AfectaNomina,
    TipoAfectacionNomina,
    MontoAfectacion
FROM dbo.CAT_TIPO_INCIDENCIA
WHERE Clave = 'RETARDO'
  AND Estatus = 1;";

            TipoIncidenciaDto? tipo =
                await conn
                    .QueryFirstOrDefaultAsync<
                        TipoIncidenciaDto>(
                        new CommandDefinition(
                            sqlTipo,
                            transaction:
                                transaction,
                            cancellationToken:
                                ct));

            if (tipo == null)
            {
                throw new InvalidOperationException(
                    "No existe una configuración activa para la incidencia RETARDO.");
            }

            const string sql = @"
INSERT INTO dbo.Incidencias
(
    TipoIncidenciaId,
    NumeroUsuario,
    ServicioId,
    AsistenciaId,
    FechaIncidencia,
    Descripcion,
    AfectaNomina,
    TipoAfectacionNomina,
    MontoAfectacion,
    Estatus,
    UsuarioRegistro,
    FechaRegistro
)
OUTPUT INSERTED.IncidenciaId
VALUES
(
    @TipoIncidenciaId,
    @NumeroUsuario,
    @ServicioId,
    @AsistenciaId,
    @FechaIncidencia,
    @Descripcion,
    @AfectaNomina,
    @TipoAfectacionNomina,
    @MontoAfectacion,
    1,
    @UsuarioRegistro,
    @FechaRegistro
);";

            return await conn.ExecuteScalarAsync<long>(
                new CommandDefinition(
                    sql,
                    new
                    {
                        tipo.TipoIncidenciaId,

                        NumeroUsuario =
                            numeroUsuario,

                        ServicioId =
                            servicioId,

                        AsistenciaId =
                            asistenciaId,

                        FechaIncidencia =
                            fechaHoraActual,

                        Descripcion =
                            $"Retardo de {minutosRetardo} minuto(s). " +
                            $"Tolerancia permitida: {MINUTOS_TOLERANCIA_RETARDO} minutos.",

                        tipo.AfectaNomina,

                        tipo.TipoAfectacionNomina,

                        tipo.MontoAfectacion,

                        UsuarioRegistro =
                            numeroUsuario,

                        FechaRegistro =
                            fechaHoraActual
                    },
                    transaction,
                    cancellationToken: ct));
        }

        #endregion

        #region GEOLOCALIZACION

        private string? ValidarGeolocalizacion(
            double? latitud,
            double? longitud)
        {
            if (!latitud.HasValue)
            {
                return
                    "La latitud es obligatoria para registrar el Check-In.";
            }

            if (!longitud.HasValue)
            {
                return
                    "La longitud es obligatoria para registrar el Check-In.";
            }

            if (latitud.Value < -90 ||
                latitud.Value > 90)
            {
                return
                    "La latitud debe encontrarse entre -90 y 90.";
            }

            if (longitud.Value < -180 ||
                longitud.Value > 180)
            {
                return
                    "La longitud debe encontrarse entre -180 y 180.";
            }

            return null;
        }

        #endregion

        #region FECHA Y HORARIO

        private async Task<DateTime>
            ObtenerFechaServidorAsync(
                SqlConnection conn,
                CancellationToken ct)
        {
            return await conn
                .ExecuteScalarAsync<DateTime>(
                    new CommandDefinition(
                        "SELECT SYSDATETIME();",
                        cancellationToken: ct));
        }

        private bool FechaDentroDeAsignacion(
            DateTime fecha,
            ServicioEmpleadoCheckInDto asignacion)
        {
            if (fecha.Date <
                asignacion.FechaInicio.Date)
            {
                return false;
            }

            if (asignacion.FechaFin.HasValue &&
                fecha.Date >
                asignacion.FechaFin.Value.Date)
            {
                return false;
            }

            return true;
        }

        private byte ObtenerDiaSemana(
            DateTime fecha)
        {
            return fecha.DayOfWeek switch
            {
                DayOfWeek.Monday => 1,
                DayOfWeek.Tuesday => 2,
                DayOfWeek.Wednesday => 3,
                DayOfWeek.Thursday => 4,
                DayOfWeek.Friday => 5,
                DayOfWeek.Saturday => 6,
                DayOfWeek.Sunday => 7,

                _ => throw new InvalidOperationException(
                    "Día de semana inválido.")
            };
        }

        private (
            DateTime FechaHoraCheckIn,
            bool EsRetardo,
            int? MinutosRetardo)
            CalcularHoraCheckIn(
                DateTime entradaProgramada,
                DateTime fechaHoraActual)
        {
            if (fechaHoraActual <
                entradaProgramada)
            {
                return (
                    entradaProgramada,
                    false,
                    null);
            }

            DateTime limiteTolerancia =
                entradaProgramada.AddMinutes(
                    MINUTOS_TOLERANCIA_RETARDO);

            if (fechaHoraActual <=
                limiteTolerancia)
            {
                return (
                    fechaHoraActual,
                    false,
                    null);
            }

            int minutosRetardo =
                (int)Math.Ceiling(
                    (
                        fechaHoraActual -
                        entradaProgramada
                    ).TotalMinutes);

            return (
                fechaHoraActual,
                true,
                minutosRetardo);
        }

        #endregion

        #region TURNO OFICINA

        private async Task<TurnoCheckInDto?> ObtenerTurnoOficinaAsync(
            SqlConnection conn,
            string numeroUsuario,
            DateTime fechaHoraActual,
            CancellationToken ct)
        {
            DateTime hoy = fechaHoraActual.Date;
            DateTime ayer = hoy.AddDays(-1);

            byte diaHoy = ObtenerDiaSemana(hoy);
            byte diaAyer = ObtenerDiaSemana(ayer);

            const string sql = @"
SELECT
    HorarioOficinaId,
    UsuarioAsignado,
    DiaSemana,
    HoraInicio,
    HoraFin,
    CruzaDia,
    FechaInicioVigencia,
    FechaFinVigencia
FROM dbo.HorariosOficina
WHERE UsuarioAsignado = @NumeroUsuario
  AND Estatus = 1
  AND DiaSemana IN (@DiaHoy, @DiaAyer)
  AND FechaInicioVigencia <= @Hoy
  AND (FechaFinVigencia IS NULL OR FechaFinVigencia >= @Ayer);";

            IEnumerable<HorarioOficinaCheckInDto> horarios =
                await conn.QueryAsync<HorarioOficinaCheckInDto>(
                    new CommandDefinition(
                        sql,
                        new
                        {
                            NumeroUsuario = numeroUsuario,
                            DiaHoy = diaHoy,
                            DiaAyer = diaAyer,
                            Hoy = hoy,
                            Ayer = ayer
                        },
                        cancellationToken: ct));

            var candidatos = new List<TurnoCheckInDto>();

            foreach (HorarioOficinaCheckInDto horario in horarios)
            {
                foreach (DateTime fecha in new[] { ayer, hoy })
                {
                    if (ObtenerDiaSemana(fecha) != horario.DiaSemana)
                        continue;

                    if (fecha < horario.FechaInicioVigencia.Date)
                        continue;

                    if (horario.FechaFinVigencia.HasValue &&
                        fecha > horario.FechaFinVigencia.Value.Date)
                        continue;

                    DateTime entrada = fecha.Add(horario.HoraInicio);
                    DateTime salida = fecha.Add(horario.HoraFin);

                    if (horario.CruzaDia)
                        salida = salida.AddDays(1);

                    if (salida <= entrada)
                        continue;

                    bool activo =
                        fechaHoraActual >= entrada &&
                        fechaHoraActual <= salida;

                    bool proximoHoy =
                        fecha == hoy &&
                        entrada > fechaHoraActual;

                    if (!activo && !proximoHoy)
                        continue;

                    candidatos.Add(new TurnoCheckInDto
                    {
                        TipoOrigen = ORIGEN_OFICINA,
                        HorarioOficinaId = horario.HorarioOficinaId,
                        ServicioId = null,
                        ServicioEmpleadoId = null,
                        ServicioSupervisorId = null,
                        FechaTurno = fecha,
                        EntradaProgramada = entrada,
                        SalidaProgramada = salida,
                        EsActivo = activo
                    });
                }
            }

            return candidatos
                .OrderByDescending(x => x.EsActivo)
                .ThenBy(x => Math.Abs(
                    (fechaHoraActual - x.EntradaProgramada).TotalSeconds))
                .FirstOrDefault();
        }

        #endregion

        #region CHECK-IN OFICINA

        private async Task<ResponseModel<CheckInResponse>>
            ProcesarCheckInOficinaAsync(
                SqlConnection conn,
                CheckInRequest data,
                TurnoCheckInDto turno,
                string numeroUsuario,
                DateTime fechaHoraActual,
                CancellationToken ct)
        {
            var response =
                new ResponseModel<CheckInResponse>();

            if (!turno.HorarioOficinaId.HasValue ||
                turno.ServicioId.HasValue ||
                turno.ServicioEmpleadoId.HasValue ||
                turno.ServicioSupervisorId.HasValue)
            {
                response.isSuccess = false;
                response.code = 409;
                response.message =
                    "El turno no corresponde a personal de oficina.";

                return response;
            }

            var controlHora =
                CalcularHoraCheckIn(
                    turno.EntradaProgramada,
                    fechaHoraActual);

            using var transaction =
                conn.BeginTransaction(
                    System.Data.IsolationLevel.Serializable);

            try
            {
                #region VALIDAR HORARIO VIGENTE

                const string sqlHorario = @"
SELECT COUNT(1)

FROM dbo.HorariosOficina
    WITH (UPDLOCK, HOLDLOCK)

WHERE HorarioOficinaId = @HorarioOficinaId

    AND UsuarioAsignado = @NumeroUsuario

    AND DiaSemana = @DiaSemana

    AND Estatus = 1

    AND FechaInicioVigencia <= @FechaTurno

    AND
    (
        FechaFinVigencia IS NULL

        OR FechaFinVigencia >= @FechaTurno
    );";

                int horarioValido =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlHorario,
                            new
                            {
                                turno.HorarioOficinaId,

                                NumeroUsuario =
                                    numeroUsuario,

                                DiaSemana =
                                    ObtenerDiaSemana(turno.FechaTurno),

                                FechaTurno =
                                    turno.FechaTurno.Date
                            },
                            transaction,
                            cancellationToken: ct));

                if (horarioValido != 1)
                {
                    transaction.Rollback();

                    response.isSuccess = false;
                    response.code = 409;
                    response.message =
                        "El horario de oficina ya no está vigente.";

                    return response;
                }

                #endregion

                #region VALIDAR EXCLUSIVIDAD OPERATIVA

                const string sqlConflicto = @"
SELECT COUNT(1)

FROM dbo.DatosGeneralesEmpleado E

WHERE LTRIM(RTRIM(E.UsuarioAsignado)) =
    @NumeroUsuario

    AND
    (
        EXISTS
        (
            SELECT 1

            FROM dbo.ServicioEmpleado SE
                WITH (UPDLOCK, HOLDLOCK)

            WHERE SE.EmpleadoId = E.ID

                AND SE.FechaInicio <= @FechaTurno

                AND
                (
                    SE.FechaFin IS NULL

                    OR SE.FechaFin >= @FechaTurno
                )
        )

        OR EXISTS
        (
            SELECT 1

            FROM dbo.FN_Servicio_SupervisionJornadas
            (
                NULL,
                E.ID,
                @FechaTurno
            ) SS
        )
    );";

                int conflicto =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlConflicto,
                            new
                            {
                                NumeroUsuario =
                                    numeroUsuario,

                                FechaTurno =
                                    turno.FechaTurno.Date
                            },
                            transaction,
                            cancellationToken: ct));

                if (conflicto != 0)
                {
                    transaction.Rollback();

                    response.isSuccess = false;
                    response.code = 409;
                    response.message =
                        "El empleado tiene una asignación vigente como guardia o supervisor.";

                    return response;
                }

                #endregion

                #region VALIDAR DUPLICADOS

                const string sqlDuplicado = @"
SELECT COUNT(1)

FROM dbo.Asistencia
    WITH (UPDLOCK, HOLDLOCK)

WHERE NumeroEmpleadoEntrante = @NumeroUsuario

    AND Estatus <> @EstatusCancelada

    AND
    (
        (
            HorarioOficinaId IS NOT NULL

            AND FechaTurno = @FechaTurno
        )

        OR

        (
            Estatus = @EstatusEnTurno

            AND FechaHoraCheckOut IS NULL
        )
    );";

                int duplicados =
                    await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlDuplicado,
                            new
                            {
                                NumeroUsuario =
                                    numeroUsuario,

                                FechaTurno =
                                    turno.FechaTurno.Date,

                                EstatusCancelada =
                                    ESTATUS_CANCELADA,

                                EstatusEnTurno =
                                    ESTATUS_EN_TURNO
                            },
                            transaction,
                            cancellationToken: ct));

                if (duplicados != 0)
                {
                    transaction.Rollback();

                    response.isSuccess = false;
                    response.code = 409;
                    response.message =
                        "Ya existe una asistencia de oficina para el día o una asistencia activa.";

                    return response;
                }

                #endregion

                #region REGISTRAR ASISTENCIA

                const string sqlInsert = @"
INSERT INTO dbo.Asistencia
(
    ServicioId,
    ServicioEmpleadoId,
    ServicioSupervisorId,
    HorarioOficinaId,
    NumeroEmpleadoEntrante,
    NumeroEmpleadoSaliente,
    FechaTurno,
    FechaHoraEntradaProgramada,
    FechaHoraSalidaProgramada,
    FechaHoraCheckIn,
    FechaHoraCheckOut,
    EsRetardo,
    MinutosRetardo,
    Geolocalizacion,
    Estatus,
    FechaRegistro,
    UsuarioRegistro
)
OUTPUT INSERTED.AsistenciaId
VALUES
(
    NULL,
    NULL,
    NULL,
    @HorarioOficinaId,
    @NumeroUsuario,
    NULL,
    @FechaTurno,
    @EntradaProgramada,
    @SalidaProgramada,
    @FechaHoraActual,
    NULL,
    @EsRetardo,
    @MinutosRetardo,
    geography::Point(@Latitud, @Longitud, 4326),
    @EstatusEnTurno,
    @FechaHoraActual,
    @NumeroUsuario
);";

                long asistenciaId =
                    await conn.ExecuteScalarAsync<long>(
                        new CommandDefinition(
                            sqlInsert,
                            new
                            {
                                turno.HorarioOficinaId,

                                NumeroUsuario =
                                    numeroUsuario,

                                FechaTurno =
                                    turno.FechaTurno.Date,

                                EntradaProgramada =
                                    turno.EntradaProgramada,

                                SalidaProgramada =
                                    turno.SalidaProgramada,

                                FechaHoraActual =
                                    fechaHoraActual,

                                controlHora.EsRetardo,

                                controlHora.MinutosRetardo,

                                Latitud =
                                    data.Latitud!.Value,

                                Longitud =
                                    data.Longitud!.Value,

                                EstatusEnTurno =
                                    ESTATUS_EN_TURNO
                            },
                            transaction,
                            cancellationToken: ct));

                #endregion

                #region REGISTRAR RETARDO

                long? incidenciaRetardoId = null;

                if (controlHora.EsRetardo &&
                    controlHora.MinutosRetardo.HasValue)
                {
                    incidenciaRetardoId =
                        await RegistrarIncidenciaRetardoAsync(
                            conn,
                            transaction,
                            asistenciaId,
                            null,
                            numeroUsuario,
                            fechaHoraActual,
                            controlHora.MinutosRetardo.Value,
                            ct);
                }

                #endregion

                #region COMMIT

                transaction.Commit();

                #endregion

                #region RESPONSE

                response.isSuccess = true;
                response.code = 200;

                response.message =
                    "Check-In registrado correctamente.";

                response.desc =
                    "Check-In de oficina registrado correctamente.";

                response.data =
                    new CheckInResponse
                    {
                        AsistenciaId =
                            asistenciaId,

                        ServicioEmpleadoId =
                            null,

                        ServicioSupervisorId =
                            null,

                        HorarioOficinaId =
                            turno.HorarioOficinaId,

                        ServicioId =
                            null,

                        NumeroEmpleadoEntrante =
                            numeroUsuario,

                        NumeroEmpleadoSaliente =
                            null,

                        FechaTurno =
                            turno.FechaTurno.Date,

                        FechaHoraEntradaProgramada =
                            turno.EntradaProgramada,

                        FechaHoraSalidaProgramada =
                            turno.SalidaProgramada,

                        FechaHoraCheckIn =
                            fechaHoraActual,

                        EsRetardo =
                            controlHora.EsRetardo,

                        MinutosRetardo =
                            controlHora.MinutosRetardo,

                        IncidenciaRetardoId =
                            incidenciaRetardoId,

                        Estatus =
                            ESTATUS_EN_TURNO,

                        EstatusDescripcion =
                            "En turno"
                    };

                return response;

                #endregion
            }
            catch
            {
                try
                {
                    transaction.Rollback();
                }
                catch
                {
                }

                throw;
            }
        }

        #endregion


    }
}