using CerberusBusinessService.Models.DTO;
using CerberusBusinessService.Models.DTO.Servicios;
using Dapper;
using Microsoft.Data.SqlClient;

namespace CerberusBusinessService.Functions.Servicios
{
    public class ServiciosFunctions
    {
        #region PROPIEDADES

        private readonly string _csCerberus;

        #endregion

        #region CONSTRUCTOR

        public ServiciosFunctions(IConfiguration config)
        {
            _csCerberus = config.GetConnectionString("DefaultConnection")!;
        }

        #endregion

        #region COMMIT SERVICIO

        public async Task<ResponseModel<CommitServicioResponse>> CommitServicioAsync(
            CommitServicioRequest request,
            string usuarioOperacion,
            CancellationToken ct)
        {
            var response = new ResponseModel<CommitServicioResponse>();

            try
            {
                var advertencias = ValidarConfiguracion(request);

                if (string.IsNullOrWhiteSpace(usuarioOperacion))
                {
                    throw new ArgumentException(
                        "No se identificó al usuario de operación.");
                }

                usuarioOperacion = usuarioOperacion.Trim();

                if (usuarioOperacion.Length > 50)
                {
                    throw new ArgumentException(
                        "El identificador del usuario excede 50 caracteres.");
                }

                bool esNuevo = request.ServicioId == 0;

                DateTime fechaVigencia =
                    request.Horarios[0].FechaInicioVigencia.Date;

                using var conn = new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                using var tx = conn.BeginTransaction(
                    System.Data.IsolationLevel.Serializable);

                try
                {
                    #region VALIDAR CATALOGOS

                    const string sqlTipo = @"
SELECT COUNT(1)
FROM dbo.CAT_TipoServicio
WHERE TipoServicioId = @Id
  AND Activo = 1;";

                    int tipoExiste = await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlTipo,
                            new
                            {
                                Id = request.TipoServicioId
                            },
                            tx,
                            cancellationToken: ct));

                    if (tipoExiste == 0)
                    {
                        throw new ArgumentException(
                            "El tipo de servicio no existe o está inactivo.");
                    }

                    const string sqlActividad = @"
SELECT COUNT(1)
FROM dbo.CAT_ACTIVIDADES_SERVICIO
WHERE IdActividadServ = @Id;";

                    int actividadExiste = await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlActividad,
                            new
                            {
                                Id = request.IdActividadServ
                            },
                            tx,
                            cancellationToken: ct));

                    if (actividadExiste == 0)
                    {
                        throw new ArgumentException(
                            "La actividad del servicio no existe.");
                    }

                    #endregion


                    #region PARAMETROS DEL SERVICIO

                    // Campo legado conservado temporalmente.
                    // La cobertura definitiva se obtiene de
                    // Servicios_Turnos.CantidadGuardias.

                    int cantidadLegada =
                        request.Turnos.Max(x => x.CantidadGuardias);

                    var parametros = new
                    {
                        request.ServicioId,
                        request.ClienteId,

                        NombreServicio =
                            request.NombreServicio.Trim(),

                        Descripcion =
                            request.Descripcion?.Trim(),

                        request.TipoServicioId,
                        request.IdActividadServ,

                        Direccion =
                            request.Direccion?.Trim(),

                        request.Latitud,
                        request.Longitud,
                        request.RadioEntradaMetros,
                        request.EsEventual,

                        CantidadEmpleadosRequeridos =
                            cantidadLegada
                    };

                    int servicioId;

                    #endregion


                    #region ALTA DEL SERVICIO

                    if (esNuevo)
                    {
                        const string sqlAlta = @"
INSERT INTO dbo.Servicio
(
    ClienteId,
    NombreServicio,
    Descripcion,
    Estatus,
    FechaAlta,
    TipoServicioId,
    CantidadEmpleadosRequeridos,
    IdActividadServ,
    Direccion,
    Latitud,
    Longitud,
    RadioEntradaMetros,
    EsEventual
)
OUTPUT INSERTED.ServicioId
VALUES
(
    @ClienteId,
    @NombreServicio,
    @Descripcion,
    1,
    SYSDATETIME(),
    @TipoServicioId,
    @CantidadEmpleadosRequeridos,
    @IdActividadServ,
    @Direccion,
    @Latitud,
    @Longitud,
    @RadioEntradaMetros,
    @EsEventual
);";

                        servicioId = await conn.ExecuteScalarAsync<int>(
                            new CommandDefinition(
                                sqlAlta,
                                parametros,
                                tx,
                                cancellationToken: ct));
                    }

                    #endregion


                    #region MODIFICACION DEL SERVICIO

                    else
                    {
                        const string sqlExiste = @"
SELECT Estatus
FROM dbo.Servicio WITH (UPDLOCK, HOLDLOCK)
WHERE ServicioId = @ServicioId;";

                        bool? estatusActual =
                            await conn.QuerySingleOrDefaultAsync<bool?>(
                                new CommandDefinition(
                                    sqlExiste,
                                    new
                                    {
                                        request.ServicioId
                                    },
                                    tx,
                                    cancellationToken: ct));

                        if (!estatusActual.HasValue)
                        {
                            throw new KeyNotFoundException(
                                "Servicio no encontrado.");
                        }

                        if (!estatusActual.Value)
                        {
                            throw new InvalidOperationException(
                                "No se permite modificar un servicio dado de baja.");
                        }

                        const string sqlActualizar = @"
UPDATE dbo.Servicio
SET
    ClienteId = @ClienteId,
    NombreServicio = @NombreServicio,
    Descripcion = @Descripcion,
    TipoServicioId = @TipoServicioId,
    CantidadEmpleadosRequeridos = @CantidadEmpleadosRequeridos,
    IdActividadServ = @IdActividadServ,
    Direccion = @Direccion,
    Latitud = @Latitud,
    Longitud = @Longitud,
    RadioEntradaMetros = @RadioEntradaMetros,
    EsEventual = @EsEventual
WHERE ServicioId = @ServicioId
  AND Estatus = 1;";

                        int registrosActualizados =
                            await conn.ExecuteAsync(
                                new CommandDefinition(
                                    sqlActualizar,
                                    parametros,
                                    tx,
                                    cancellationToken: ct));

                        if (registrosActualizados != 1)
                        {
                            throw new InvalidOperationException(
                                "No fue posible actualizar el servicio.");
                        }

                        servicioId = request.ServicioId;
                    }

                    #endregion


                    #region CIERRE DE CONFIGURACION ANTERIOR

                    if (!esNuevo)
                    {
                        var parametrosVigencia = new
                        {
                            ServicioId = servicioId,
                            FechaVigencia = fechaVigencia,
                            UsuarioOperacion = usuarioOperacion
                        };

                        // Cerrar exclusivamente las configuraciones
                        // anteriores que todavía alcanzan la nueva
                        // fecha de vigencia.

                        const string sqlCerrarHorarios = @"
UPDATE dbo.Servicios_Horarios
SET FechaFinVigencia =
    DATEADD(DAY, -1, @FechaVigencia)
WHERE ServicioId = @ServicioId
  AND Estatus = 1
  AND FechaInicioVigencia < @FechaVigencia
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  );";

                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlCerrarHorarios,
                                parametrosVigencia,
                                tx,
                                cancellationToken: ct));

                        const string sqlCerrarTurnos = @"
UPDATE dbo.Servicios_Turnos
SET
    FechaFinVigencia =
        DATEADD(DAY, -1, @FechaVigencia),

    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion
WHERE ServicioId = @ServicioId
  AND Estatus = 1
  AND FechaInicioVigencia < @FechaVigencia
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  );";

                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlCerrarTurnos,
                                parametrosVigencia,
                                tx,
                                cancellationToken: ct));

                        // Desactivar configuraciones programadas
                        // que serán sustituidas por la nueva versión.
                        // No eliminar registros históricos.

                        const string sqlDesactivarHorarios = @"
UPDATE dbo.Servicios_Horarios
SET Estatus = 0
WHERE ServicioId = @ServicioId
  AND Estatus = 1
  AND FechaInicioVigencia >= @FechaVigencia;";

                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlDesactivarHorarios,
                                parametrosVigencia,
                                tx,
                                cancellationToken: ct));

                        const string sqlDesactivarTurnos = @"
UPDATE dbo.Servicios_Turnos
SET
    Estatus = 0,
    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion
WHERE ServicioId = @ServicioId
  AND Estatus = 1
  AND FechaInicioVigencia >= @FechaVigencia;";

                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlDesactivarTurnos,
                                parametrosVigencia,
                                tx,
                                cancellationToken: ct));
                    }

                    #endregion


                    #region REGISTRAR HORARIOS OPERATIVOS

                    const string sqlInsertarHorario = @"
INSERT INTO dbo.Servicios_Horarios
(
    ServicioId,
    DiaSemana,
    HoraInicio,
    HoraFin,
    CruzaDia,
    FechaInicioVigencia,
    FechaFinVigencia,
    Estatus
)
VALUES
(
    @ServicioId,
    @DiaSemana,
    @HoraInicio,
    @HoraFin,
    @CruzaDia,
    @FechaInicioVigencia,
    NULL,
    1
);";

                    foreach (var horario in request.Horarios
                        .OrderBy(x => x.DiaSemana)
                        .ThenBy(x => x.HoraInicio))
                    {
                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlInsertarHorario,
                                new
                                {
                                    ServicioId = servicioId,
                                    horario.DiaSemana,
                                    horario.HoraInicio,
                                    horario.HoraFin,
                                    horario.CruzaDia,

                                    FechaInicioVigencia =
                                        fechaVigencia
                                },
                                tx,
                                cancellationToken: ct));
                    }

                    #endregion


                    #region REGISTRAR TURNOS

                    const string sqlInsertarTurno = @"
INSERT INTO dbo.Servicios_Turnos
(
    ServicioId,
    NombreTurno,
    DiaSemana,
    HoraEntrada,
    HoraSalida,
    CruzaDia,
    DescansoMinutos,
    CantidadGuardias,
    FechaInicioVigencia,
    FechaFinVigencia,
    Estatus,
    UsuarioAlta
)
VALUES
(
    @ServicioId,
    @NombreTurno,
    @DiaSemana,
    @HoraEntrada,
    @HoraSalida,
    @CruzaDia,
    @DescansoMinutos,
    @CantidadGuardias,
    @FechaInicioVigencia,
    NULL,
    1,
    @UsuarioAlta
);";

                    foreach (var turno in request.Turnos
                        .OrderBy(x => x.DiaSemana)
                        .ThenBy(x => x.HoraEntrada))
                    {
                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlInsertarTurno,
                                new
                                {
                                    ServicioId = servicioId,

                                    NombreTurno =
                                        turno.NombreTurno.Trim(),

                                    turno.DiaSemana,
                                    turno.HoraEntrada,
                                    turno.HoraSalida,
                                    turno.CruzaDia,
                                    turno.DescansoMinutos,
                                    turno.CantidadGuardias,

                                    FechaInicioVigencia =
                                        fechaVigencia,

                                    UsuarioAlta =
                                        usuarioOperacion
                                },
                                tx,
                                cancellationToken: ct));
                    }

                    #endregion


                    #region CONFIRMAR OPERACION

                    tx.Commit();

                    response.isSuccess = true;
                    response.code = 200;

                    response.message = esNuevo
                        ? "Servicio registrado correctamente."
                        : "Servicio actualizado correctamente.";

                    response.desc = null;

                    response.data = new CommitServicioResponse
                    {
                        ServicioId = servicioId,
                        EsNuevo = esNuevo,
                        Advertencias = advertencias
                    };

                    #endregion
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
            }

            #region MANEJO DE EXCEPCIONES

            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                response.isSuccess = false;
                response.code = 400;
                response.message = "Configuración de servicio inválida.";
                response.desc = ex.Message;
                response.data = null;
            }
            catch (KeyNotFoundException ex)
            {
                response.isSuccess = false;
                response.code = 404;
                response.message = ex.Message;
                response.desc = null;
                response.data = null;
            }
            catch (InvalidOperationException ex)
            {
                response.isSuccess = false;
                response.code = 409;
                response.message = ex.Message;
                response.desc = null;
                response.data = null;
            }
            catch (SqlException)
            {
                response.isSuccess = false;
                response.code = 500;
                response.message = "Error de base de datos al guardar el servicio.";
                response.desc = null;
                response.data = null;
            }
            catch (Exception)
            {
                response.isSuccess = false;
                response.code = 500;
                response.message = "Error al registrar o actualizar el servicio.";
                response.desc = null;
                response.data = null;
            }

            #endregion

            return response;
        }

        #endregion

        #region OBTENER SERVICIOS

        public async Task<ResponseModel<List<ListadoServicioResponse>>>
            ObtenerServiciosAsync(CancellationToken ct)
        {
            var response =
                new ResponseModel<List<ListadoServicioResponse>>();

            try
            {
                using var conn = new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                const string sql = @"

WITH ServiciosBase AS
(
    SELECT
        S.ServicioId,
        S.ClienteId,
        S.NombreServicio,
        S.Descripcion,
        S.Estatus,
        S.FechaAlta,
        S.TipoServicioId,
        S.IdActividadServ,
        S.Direccion
    FROM dbo.Servicio S
),
TurnosVigentes AS
(
    SELECT
        ST.ServicioTurnoId,
        ST.ServicioId,
        ST.DiaSemana,
        ST.CantidadGuardias,

        DATEDIFF(
            SECOND,
            CAST('00:00:00' AS TIME),
            ST.HoraEntrada
        ) AS InicioSegundo,

        DATEDIFF(
            SECOND,
            CAST('00:00:00' AS TIME),
            ST.HoraSalida
        ) + CASE
            WHEN ST.CruzaDia = 1 THEN 86400
            ELSE 0
        END AS FinSegundo

    FROM dbo.Servicios_Turnos ST

    WHERE ST.Estatus = 1
      AND ST.FechaInicioVigencia <= @FechaActual
      AND
      (
          ST.FechaFinVigencia IS NULL
          OR ST.FechaFinVigencia >= @FechaActual
      )
),
CoberturaBase AS
(
    SELECT
        ServicioId,
        MAX(CantidadGuardias)
            AS CantidadEmpleadosRequeridos
    FROM TurnosVigentes
    GROUP BY ServicioId
),
EmpleadoBase AS
(
    SELECT
        SE.ServicioId,

        ISNULL(
            SE.EmpleadoCubiertoId,
            SE.EmpleadoId
        ) AS EmpleadoCoberturaId,

        DATEDIFF(
            SECOND,
            CAST('00:00:00' AS TIME),
            SE.HoraEntrada
        ) AS InicioSegundo,

        DATEDIFF(
            SECOND,
            CAST('00:00:00' AS TIME),
            SE.HoraSalida
        ) + CASE
            WHEN SE.SalidaDiaSiguiente = 1 THEN 86400
            ELSE 0
        END AS FinSegundo

    FROM dbo.ServicioEmpleado SE

    WHERE SE.FechaInicio <= @FechaActual
      AND
      (
          SE.FechaFin IS NULL
          OR SE.FechaFin >= @FechaActual
      )
),
EmpleadoIntervalos AS
(
    SELECT
        EB.ServicioId,
        EB.EmpleadoCoberturaId,

        EB.InicioSegundo +
            D.Desplazamiento AS InicioSegundo,

        EB.FinSegundo +
            D.Desplazamiento AS FinSegundo

    FROM EmpleadoBase EB

    CROSS JOIN
    (
        VALUES
            (-86400),
            (0),
            (86400)
    ) D(Desplazamiento)

    WHERE EB.FinSegundo > EB.InicioSegundo
),
SupervisorBase AS
(
    SELECT
        SS.ServicioId,
        SS.SupervisorEmpleadoId,

        DATEDIFF(
            SECOND,
            CAST('00:00:00' AS TIME),
            SS.HoraEntrada
        ) AS InicioSegundo,

        DATEDIFF(
            SECOND,
            CAST('00:00:00' AS TIME),
            SS.HoraSalida
        ) + CASE
            WHEN SS.SalidaDiaSiguiente = 1 THEN 86400
            ELSE 0
        END AS FinSegundo

    FROM dbo.ServicioSupervisor SS

    WHERE SS.FechaInicio <= @FechaActual
      AND
      (
          SS.FechaFin IS NULL
          OR SS.FechaFin >= @FechaActual
      )
),
SupervisorIntervalos AS
(
    SELECT
        SB.ServicioId,
        SB.SupervisorEmpleadoId,

        SB.InicioSegundo +
            D.Desplazamiento AS InicioSegundo,

        SB.FinSegundo +
            D.Desplazamiento AS FinSegundo

    FROM SupervisorBase SB

    CROSS JOIN
    (
        VALUES
            (-86400),
            (0),
            (86400)
    ) D(Desplazamiento)

    WHERE SB.FinSegundo > SB.InicioSegundo
),
Puntos AS
(
    SELECT
        T.ServicioTurnoId,
        T.ServicioId,
        T.DiaSemana,
        T.CantidadGuardias,
        T.InicioSegundo AS Punto
    FROM TurnosVigentes T

    UNION

    SELECT
        T.ServicioTurnoId,
        T.ServicioId,
        T.DiaSemana,
        T.CantidadGuardias,
        T.FinSegundo
    FROM TurnosVigentes T

    UNION

    SELECT
        T.ServicioTurnoId,
        T.ServicioId,
        T.DiaSemana,
        T.CantidadGuardias,
        EI.InicioSegundo
    FROM TurnosVigentes T
    INNER JOIN EmpleadoIntervalos EI
        ON EI.ServicioId = T.ServicioId
       AND EI.InicioSegundo > T.InicioSegundo
       AND EI.InicioSegundo < T.FinSegundo

    UNION

    SELECT
        T.ServicioTurnoId,
        T.ServicioId,
        T.DiaSemana,
        T.CantidadGuardias,
        EI.FinSegundo
    FROM TurnosVigentes T
    INNER JOIN EmpleadoIntervalos EI
        ON EI.ServicioId = T.ServicioId
       AND EI.FinSegundo > T.InicioSegundo
       AND EI.FinSegundo < T.FinSegundo

    UNION

    SELECT
        T.ServicioTurnoId,
        T.ServicioId,
        T.DiaSemana,
        T.CantidadGuardias,
        SI.InicioSegundo
    FROM TurnosVigentes T
    INNER JOIN SupervisorIntervalos SI
        ON SI.ServicioId = T.ServicioId
       AND SI.InicioSegundo > T.InicioSegundo
       AND SI.InicioSegundo < T.FinSegundo

    UNION

    SELECT
        T.ServicioTurnoId,
        T.ServicioId,
        T.DiaSemana,
        T.CantidadGuardias,
        SI.FinSegundo
    FROM TurnosVigentes T
    INNER JOIN SupervisorIntervalos SI
        ON SI.ServicioId = T.ServicioId
       AND SI.FinSegundo > T.InicioSegundo
       AND SI.FinSegundo < T.FinSegundo
),
Segmentos AS
(
    SELECT
        P.ServicioTurnoId,
        P.ServicioId,
        P.DiaSemana,
        P.CantidadGuardias,
        P.Punto AS InicioSegmento,

        LEAD(P.Punto) OVER
        (
            PARTITION BY P.ServicioTurnoId
            ORDER BY P.Punto
        ) AS FinSegmento

    FROM Puntos P
),
Evaluacion AS
(
    SELECT
        SEG.ServicioId,
        SEG.CantidadGuardias,

        CASE
            WHEN EXISTS
            (
                SELECT 1
                FROM SupervisorIntervalos SI
                WHERE SI.ServicioId = SEG.ServicioId
                  AND SI.InicioSegundo <= SEG.InicioSegmento
                  AND SI.FinSegundo >= SEG.FinSegmento
            )
            THEN 0
            ELSE 1
        END AS FaltaSupervisor,

        (
            SELECT COUNT(
                DISTINCT EI.EmpleadoCoberturaId
            )
            FROM EmpleadoIntervalos EI
            WHERE EI.ServicioId = SEG.ServicioId
              AND EI.InicioSegundo <= SEG.InicioSegmento
              AND EI.FinSegundo >= SEG.FinSegmento
        ) AS CantidadCobertura

    FROM Segmentos SEG

    WHERE SEG.FinSegmento IS NOT NULL
      AND SEG.FinSegmento > SEG.InicioSegmento
),
Incidencias AS
(
    SELECT
        SB.ServicioId,

        ISNULL(
            MAX(E.FaltaSupervisor),
            0
        ) AS FaltaSupervisor,

        ISNULL(MAX(
            CASE
                WHEN E.CantidadCobertura <
                     E.CantidadGuardias
                THEN 1
                ELSE 0
            END
        ), 0) AS FaltaCobertura,

        ISNULL(MAX(
            CASE
                WHEN E.CantidadCobertura >
                     E.CantidadGuardias
                THEN 1
                ELSE 0
            END
        ), 0) AS ExcesoCobertura

    FROM ServiciosBase SB

    LEFT JOIN Evaluacion E
        ON E.ServicioId = SB.ServicioId

    GROUP BY SB.ServicioId
),
EstatusOperativo AS
(
    SELECT
        I.ServicioId,

        CASE
            WHEN I.FaltaSupervisor +
                 I.FaltaCobertura +
                 I.ExcesoCobertura > 1
                THEN 5

            WHEN I.FaltaSupervisor = 1 THEN 2
            WHEN I.FaltaCobertura = 1 THEN 3
            WHEN I.ExcesoCobertura = 1 THEN 4

            ELSE 1
        END AS EstatusOperativo

    FROM Incidencias I
)
SELECT
    S.ServicioId,
    S.ClienteId,
    S.NombreServicio,
    S.Descripcion,
    S.Estatus,
    S.FechaAlta,
    S.TipoServicioId,

    ISNULL(TS.Clave, '')
        AS TipoServicioClave,

    ISNULL(TS.Nombre, '')
        AS TipoServicioNombre,

    ISNULL(CB.CantidadEmpleadosRequeridos, 0)
        AS CantidadEmpleadosRequeridos,

    S.IdActividadServ,
    S.Direccion,

    EO.EstatusOperativo,

    CASE
        WHEN S.Estatus = 0
            THEN 'Servicio inactivo'

        WHEN CB.ServicioId IS NULL
            THEN 'Sin configuracion vigente'

        ELSE
            CASE EO.EstatusOperativo
                WHEN 1 THEN 'Ok'
                WHEN 2 THEN 'Falta Supervisor'
                WHEN 3 THEN 'Falta cobertura'
                WHEN 4 THEN 'Exceso de cobertura'
                WHEN 5 THEN 'Varias incidencias'
            END
    END AS DesEstatusOp

FROM ServiciosBase S

LEFT JOIN dbo.CAT_TipoServicio TS
    ON TS.TipoServicioId = S.TipoServicioId

LEFT JOIN CoberturaBase CB
    ON CB.ServicioId = S.ServicioId

INNER JOIN EstatusOperativo EO
    ON EO.ServicioId = S.ServicioId

ORDER BY
    S.NombreServicio,
    S.ServicioId;";

                var parametros = new
                {
                    FechaActual = DateTime.Today
                };

                var result =
                    await conn.QueryAsync<ListadoServicioResponse>(
                        new CommandDefinition(
                            sql,
                            parametros,
                            cancellationToken: ct));

                response.isSuccess = true;
                response.code = 200;

                response.message =
                    "Listado de servicios obtenido correctamente.";

                response.desc = null;
                response.data = result.ToList();
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error de base de datos al obtener los servicios.";

                response.desc = null;
                response.data = null;
            }
            catch (Exception)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error al obtener el listado de servicios.";

                response.desc = null;
                response.data = null;
            }

            return response;
        }

        #endregion

        #region OBTENER SERVICIO

        public async Task<ResponseModel<ServicioResponse>>
            ObtenerServicioAsync(
                GetServicioRequest request,
                CancellationToken ct)
        {
            var response =
                new ResponseModel<ServicioResponse>();

            if (request == null || request.ServicioId <= 0)
            {
                response.isSuccess = false;
                response.code = 400;
                response.message = "Request inválido.";
                response.desc = "ServicioId es obligatorio.";
                response.data = null;

                return response;
            }

            try
            {
                using var conn = new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                var parametros = new
                {
                    request.ServicioId,
                    request.IncluirHistorial,
                    FechaActual = DateTime.Today
                };

                const string sql = @"

-- DATOS GENERALES DEL SERVICIO

SELECT
    S.ServicioId,
    S.ClienteId,
    S.NombreServicio,
    S.Descripcion,
    S.Estatus,
    S.FechaAlta,
    S.TipoServicioId,

    ISNULL(TS.Clave, '')
        AS TipoServicioClave,

    ISNULL(TS.Nombre, '')
        AS TipoServicioNombre,

    ISNULL(CB.CantidadEmpleadosRequeridos, 0)
        AS CantidadEmpleadosRequeridos,

    S.IdActividadServ,
    S.Direccion,
    S.Latitud,
    S.Longitud,
    S.RadioEntradaMetros,
    S.EsEventual

FROM dbo.Servicio S

LEFT JOIN dbo.CAT_TipoServicio TS
    ON TS.TipoServicioId = S.TipoServicioId

OUTER APPLY
(
    SELECT
        MAX(ST.CantidadGuardias)
            AS CantidadEmpleadosRequeridos

    FROM dbo.Servicios_Turnos ST

    WHERE ST.ServicioId = S.ServicioId
      AND ST.Estatus = 1
      AND ST.FechaInicioVigencia <= @FechaActual
      AND
      (
          ST.FechaFinVigencia IS NULL
          OR ST.FechaFinVigencia >= @FechaActual
      )
) CB

WHERE S.ServicioId = @ServicioId;


-- HORARIOS OPERATIVOS

SELECT
    ServicioHorarioId,
    ServicioId,
    DiaSemana,
    HoraInicio,
    HoraFin,
    CruzaDia,
    FechaInicioVigencia,
    FechaFinVigencia,
    Estatus,
    FechaAlta

FROM dbo.Servicios_Horarios

WHERE ServicioId = @ServicioId
  AND
  (
      @IncluirHistorial = 1
      OR
      (
          Estatus = 1
          AND FechaInicioVigencia <= @FechaActual
          AND
          (
              FechaFinVigencia IS NULL
              OR FechaFinVigencia >= @FechaActual
          )
      )
  )

ORDER BY
    FechaInicioVigencia DESC,
    DiaSemana,
    HoraInicio,
    ServicioHorarioId;


-- TURNOS CONFIGURADOS

SELECT
    ServicioTurnoId,
    ServicioId,
    NombreTurno,
    DiaSemana,
    HoraEntrada,
    HoraSalida,
    CruzaDia,
    DuracionMinutos,
    DescansoMinutos,
    CantidadGuardias,
    FechaInicioVigencia,
    FechaFinVigencia,
    Estatus,
    FechaAlta,
    UsuarioAlta,
    FechaModificacion,
    UsuarioModificacion

FROM dbo.Servicios_Turnos

WHERE ServicioId = @ServicioId
  AND
  (
      @IncluirHistorial = 1
      OR
      (
          Estatus = 1
          AND FechaInicioVigencia <= @FechaActual
          AND
          (
              FechaFinVigencia IS NULL
              OR FechaFinVigencia >= @FechaActual
          )
      )
  )

ORDER BY
    FechaInicioVigencia DESC,
    DiaSemana,
    HoraEntrada,
    ServicioTurnoId;";

                using var tx = conn.BeginTransaction(
                    System.Data.IsolationLevel.Serializable);

                ServicioResponse? servicio;

                using (var result = await conn.QueryMultipleAsync(
                    new CommandDefinition(
                        sql,
                        parametros,
                        transaction: tx,
                        cancellationToken: ct)))
                {
                    servicio =
                        await result
                            .ReadSingleOrDefaultAsync<ServicioResponse>();

                    var horarios =
                        (await result
                            .ReadAsync<ServicioHorarioResponse>())
                            .ToList();

                    var turnos =
                        (await result
                            .ReadAsync<ServicioTurnoResponse>())
                            .ToList();

                    if (servicio != null)
                    {
                        servicio.Horarios = horarios;
                        servicio.Turnos = turnos;
                    }
                }

                tx.Commit();

                if (servicio == null)
                {
                    response.isSuccess = false;
                    response.code = 404;

                    response.message =
                        "Servicio no encontrado.";

                    response.desc = null;
                    response.data = null;

                    return response;
                }

                response.isSuccess = true;
                response.code = 200;

                response.message =
                    "Información del servicio obtenida correctamente.";

                response.desc = null;
                response.data = servicio;
            }
            catch (OperationCanceledException)
                when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error de base de datos al obtener el servicio.";

                response.desc = null;
                response.data = null;
            }
            catch (Exception)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error al obtener la información del servicio.";

                response.desc = null;
                response.data = null;
            }

            return response;
        }

        #endregion

        #region VALIDACIONES DE CONFIGURACION

        private static List<string> ValidarConfiguracion(
            CommitServicioRequest request)
        {
            if (request == null)
                throw new ArgumentException(
                    "El request es obligatorio.");

            if (request.ServicioId < 0)
                throw new ArgumentException(
                    "ServicioId inválido.");

            if (request.ClienteId <= 0)
                throw new ArgumentException(
                    "ClienteId es obligatorio.");

            if (string.IsNullOrWhiteSpace(request.NombreServicio) ||
                request.NombreServicio.Trim().Length > 200)
                throw new ArgumentException(
                    "NombreServicio inválido.");

            if (request.Descripcion?.Length > 500)
                throw new ArgumentException(
                    "Descripción demasiado extensa.");

            if (request.TipoServicioId <= 0)
                throw new ArgumentException(
                    "TipoServicioId inválido.");

            if (request.IdActividadServ <= 0)
                throw new ArgumentException(
                    "IdActividadServ inválido.");

            if (!request.Latitud.HasValue ||
                !request.Longitud.HasValue ||
                !request.RadioEntradaMetros.HasValue)
                throw new ArgumentException(
                    "Latitud, longitud y radio de entrada son obligatorios.");

            if (request.Latitud < -90 ||
                request.Latitud > 90)
                throw new ArgumentException(
                    "Latitud fuera de rango.");

            if (request.Longitud < -180 ||
                request.Longitud > 180)
                throw new ArgumentException(
                    "Longitud fuera de rango.");

            if (request.RadioEntradaMetros <= 0)
                throw new ArgumentException(
                    "El radio de entrada debe ser positivo.");

            if (request.Horarios == null ||
                request.Horarios.Count == 0)
                throw new ArgumentException(
                    "El servicio debe tener horarios de operación.");

            if (request.Turnos == null ||
                request.Turnos.Count == 0)
                throw new ArgumentException(
                    "El servicio debe tener turnos configurados.");

            var advertencias = new List<string>();

            ValidarVigencias(request);

            ValidarHorariosOperativos(request.Horarios);

            ValidarTurnos(request.Turnos);

            ValidarCoberturaOperativa(
                request.Horarios,
                request.Turnos,
                advertencias);

            return advertencias;
        }


        private static void ValidarVigencias(
            CommitServicioRequest request)
        {
            DateTime hoy = DateTime.Today;

            bool esNuevo = request.ServicioId == 0;

            DateTime fechaVigencia =
                request.Horarios[0].FechaInicioVigencia.Date;

            DateTime fechaMinimaVigencia = esNuevo
                ? hoy
                : hoy.AddDays(1);

            if (fechaVigencia < fechaMinimaVigencia)
            {
                throw new ArgumentException(
                    esNuevo
                        ? "El servicio no puede iniciar en una fecha pasada."
                        : "Las modificaciones deben aplicar a partir del día siguiente.");
            }

            if (request.Horarios.Any(x =>
                x.FechaInicioVigencia.Date != fechaVigencia))
            {
                throw new ArgumentException(
                    "Todos los horarios deben tener la misma fecha de vigencia.");
            }

            if (request.Turnos.Any(x =>
                x.FechaInicioVigencia.Date != fechaVigencia))
            {
                throw new ArgumentException(
                    "Los turnos deben tener la misma fecha de vigencia que los horarios.");
            }
        }


        private static void ValidarHorariosOperativos(
            List<ServicioHorarioRequest> horarios)
        {
            foreach (var horario in horarios)
            {
                if (horario.DiaSemana < 1 ||
                    horario.DiaSemana > 7)
                {
                    throw new ArgumentException(
                        "Los días operativos deben estar entre 1 y 7.");
                }

                ValidarHora(
                    horario.HoraInicio,
                    horario.HoraFin,
                    horario.CruzaDia,
                    $"Horario del día {horario.DiaSemana}");
            }

            ValidarEmpalmesSemanales(
                horarios.Select(x => (
                    DiaSemana: x.DiaSemana,
                    Inicio: x.HoraInicio,
                    Fin: x.HoraFin,
                    CruzaDia: x.CruzaDia,
                    Descripcion:
                        $"Horario del día {x.DiaSemana}"
                )),
                "horarios operativos");
        }


        private static void ValidarTurnos(
            List<ServicioTurnoRequest> turnos)
        {
            foreach (var turno in turnos)
            {
                if (turno.DiaSemana < 1 ||
                    turno.DiaSemana > 7)
                {
                    throw new ArgumentException(
                        "Los días de los turnos deben estar entre 1 y 7.");
                }

                if (string.IsNullOrWhiteSpace(
                        turno.NombreTurno) ||
                    turno.NombreTurno.Trim().Length > 100)
                {
                    throw new ArgumentException(
                        $"Nombre de turno inválido para el día {turno.DiaSemana}.");
                }

                if (turno.DescansoMinutos < 0)
                {
                    throw new ArgumentException(
                        $"Descanso inválido para {turno.NombreTurno}.");
                }

                if (turno.CantidadGuardias <= 0)
                {
                    throw new ArgumentException(
                        $"Cantidad de guardias inválida para {turno.NombreTurno}.");
                }

                ValidarHora(
                    turno.HoraEntrada,
                    turno.HoraSalida,
                    turno.CruzaDia,
                    $"Turno {turno.NombreTurno}");

                int duracion =
                    (int)(turno.HoraSalida -
                          turno.HoraEntrada).TotalMinutes
                    + (turno.CruzaDia ? 1440 : 0);

                if (turno.DescansoMinutos >= duracion)
                {
                    throw new ArgumentException(
                        $"El descanso del turno '{turno.NombreTurno}' " +
                        "debe ser menor que su duración.");
                }
            }
        }


        private static void ValidarEmpalmesSemanales(
            IEnumerable<(
                byte DiaSemana,
                TimeSpan Inicio,
                TimeSpan Fin,
                bool CruzaDia,
                string Descripcion)> elementos,
            string tipo)
        {
            const int minutosDia = 1440;
            const int minutosSemana = 10080;

            var intervalos = elementos
                .Select(x =>
                {
                    int baseDia =
                        (x.DiaSemana - 1) * minutosDia;

                    return new
                    {
                        x.Descripcion,

                        Inicio = baseDia +
                            (int)x.Inicio.TotalMinutes,

                        Fin = baseDia +
                            (int)x.Fin.TotalMinutes +
                            (x.CruzaDia ? minutosDia : 0)
                    };
                })
                .OrderBy(x => x.Inicio)
                .ThenBy(x => x.Fin)
                .ToList();

            for (int i = 1; i < intervalos.Count; i++)
            {
                var anterior = intervalos[i - 1];
                var actual = intervalos[i];

                if (actual.Inicio < anterior.Fin)
                {
                    throw new ArgumentException(
                        $"Existe un empalme de {tipo}: " +
                        $"'{anterior.Descripcion}' y " +
                        $"'{actual.Descripcion}'.");
                }
            }

            // Validar cruce del último día de la
            // semana hacia el primer día.

            if (intervalos.Count > 0)
            {
                var primero = intervalos[0];
                var ultimo = intervalos[^1];

                if (ultimo.Fin >
                    primero.Inicio + minutosSemana)
                {
                    throw new ArgumentException(
                        $"Existe un empalme de {tipo} " +
                        "entre el último y el primer día de la semana.");
                }
            }
        }


        private static void ValidarCoberturaOperativa(
            List<ServicioHorarioRequest> horarios,
            List<ServicioTurnoRequest> turnos,
            List<string> advertencias)
        {
            const int minutosDia = 1440;

            var turnosUtilizados = new HashSet<int>();

            var turnosIndexados = turnos
                .Select((turno, indice) => new
                {
                    Turno = turno,
                    Indice = indice
                })
                .ToList();

            foreach (var horario in horarios
                .OrderBy(x => x.DiaSemana)
                .ThenBy(x => x.HoraInicio))
            {
                int inicioOperacion =
                    (int)horario.HoraInicio.TotalMinutes;

                int finOperacion =
                    (int)horario.HoraFin.TotalMinutes
                    + (horario.CruzaDia ? minutosDia : 0);

                var intervalos = turnosIndexados
                    .Where(x =>
                        x.Turno.DiaSemana ==
                        horario.DiaSemana)
                    .Select(x =>
                    {
                        int inicio =
                            (int)x.Turno.HoraEntrada.TotalMinutes;

                        int fin =
                            (int)x.Turno.HoraSalida.TotalMinutes
                            + (x.Turno.CruzaDia ? minutosDia : 0);

                        // Los turnos posteriores a medianoche
                        // pertenecen al día operativo de origen.

                        if (horario.CruzaDia &&
                            inicio < inicioOperacion)
                        {
                            inicio += minutosDia;
                            fin += minutosDia;
                        }

                        return new
                        {
                            x.Indice,
                            x.Turno,
                            Inicio = inicio,
                            Fin = fin
                        };
                    })
                    .Where(x =>
                        x.Inicio >= inicioOperacion &&
                        x.Fin <= finOperacion)
                    .OrderBy(x => x.Inicio)
                    .ThenBy(x => x.Fin)
                    .ToList();

                string descripcionFranja =
                    $"día {horario.DiaSemana}, " +
                    $"{horario.HoraInicio:hh\\:mm} a " +
                    $"{horario.HoraFin:hh\\:mm}";

                if (intervalos.Count == 0)
                {
                    throw new ArgumentException(
                        $"No hay turnos configurados para la " +
                        $"franja operativa del {descripcionFranja}.");
                }

                int cursor = inicioOperacion;

                foreach (var intervalo in intervalos)
                {
                    if (turnosUtilizados.Contains(
                        intervalo.Indice))
                    {
                        throw new ArgumentException(
                            $"El turno '{intervalo.Turno.NombreTurno}' " +
                            "pertenece a más de una franja operativa.");
                    }

                    if (intervalo.Inicio < cursor)
                    {
                        throw new ArgumentException(
                            $"Existen turnos simultáneos en la " +
                            $"franja del {descripcionFranja}.");
                    }

                    if (intervalo.Inicio > cursor)
                    {
                        throw new ArgumentException(
                            $"Existe un hueco en la configuración " +
                            $"de turnos del {descripcionFranja}.");
                    }

                    cursor = intervalo.Fin;

                    turnosUtilizados.Add(
                        intervalo.Indice);
                }

                if (cursor != finOperacion)
                {
                    throw new ArgumentException(
                        $"Los turnos no cubren completamente " +
                        $"la franja del {descripcionFranja}.");
                }

                int duracionMaxima = intervalos.Max(
                    x => x.Fin - x.Inicio);

                foreach (var intervalo in intervalos)
                {
                    int duracion =
                        intervalo.Fin - intervalo.Inicio;

                    if (duracion < duracionMaxima)
                    {
                        advertencias.Add(
                            $"Día {horario.DiaSemana}: " +
                            $"el turno '{intervalo.Turno.NombreTurno}' " +
                            $"tiene {duracion} minutos frente a " +
                            $"{duracionMaxima} minutos del turno más largo. " +
                            "Se permite la configuración con jornada reducida.");
                    }
                }
            }

            var turnosFueraDeHorario = turnosIndexados
                .Where(x =>
                    !turnosUtilizados.Contains(x.Indice))
                .ToList();

            if (turnosFueraDeHorario.Count > 0)
            {
                string nombres = string.Join(
                    ", ",
                    turnosFueraDeHorario.Select(x =>
                        $"{x.Turno.NombreTurno} " +
                        $"(día {x.Turno.DiaSemana})"));

                throw new ArgumentException(
                    "Existen turnos fuera de las franjas " +
                    $"operativas configuradas: {nombres}.");
            }
        }


        private static void ValidarHora(
            TimeSpan entrada,
            TimeSpan salida,
            bool cruzaDia,
            string descripcion)
        {
            if (entrada < TimeSpan.Zero ||
                salida < TimeSpan.Zero ||
                entrada >= TimeSpan.FromDays(1) ||
                salida >= TimeSpan.FromDays(1))
            {
                throw new ArgumentException(
                    $"{descripcion}: hora fuera del rango válido.");
            }

            if (entrada.Ticks % TimeSpan.TicksPerMinute != 0 ||
                salida.Ticks % TimeSpan.TicksPerMinute != 0)
            {
                throw new ArgumentException(
                    $"{descripcion}: los horarios deben " +
                    "expresarse en minutos completos.");
            }

            if (!cruzaDia && salida <= entrada)
            {
                throw new ArgumentException(
                    $"{descripcion}: la salida debe ser " +
                    "posterior a la entrada.");
            }

            if (cruzaDia && salida > entrada)
            {
                throw new ArgumentException(
                    $"{descripcion}: CruzaDia no coincide " +
                    "con las horas.");
            }

            int duracion =
                (int)(salida - entrada).TotalMinutes
                + (cruzaDia ? 1440 : 0);

            if (duracion <= 0 || duracion > 1440)
            {
                throw new ArgumentException(
                    $"{descripcion}: duración fuera " +
                    "del rango de 1 a 1440 minutos.");
            }
        }

        #endregion


    }
}