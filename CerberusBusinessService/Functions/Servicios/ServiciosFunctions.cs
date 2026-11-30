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
                    throw new ArgumentException("No se identificó al usuario de operación.");

                if (usuarioOperacion.Length > 50)
                    throw new ArgumentException("El identificador del usuario excede 50 caracteres.");

                using var conn = new SqlConnection(_csCerberus);
                await conn.OpenAsync(ct);

                using var tx = conn.BeginTransaction(System.Data.IsolationLevel.Serializable);

                try
                {
                    const string sqlTipo = @"
SELECT COUNT(1)
FROM dbo.CAT_TipoServicio
WHERE TipoServicioId = @Id
  AND Activo = 1;";

                    if (await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlTipo,
                            new { Id = request.TipoServicioId },
                            tx,
                            cancellationToken: ct)) == 0)
                    {
                        throw new ArgumentException("El tipo de servicio no existe o está inactivo.");
                    }

                    const string sqlActividad = @"
SELECT COUNT(1)
FROM dbo.CAT_ACTIVIDADES_SERVICIO
WHERE IdActividadServ = @Id;";

                    if (await conn.ExecuteScalarAsync<int>(
                        new CommandDefinition(
                            sqlActividad,
                            new { Id = request.IdActividadServ },
                            tx,
                            cancellationToken: ct)) == 0)
                    {
                        throw new ArgumentException("La actividad del servicio no existe.");
                    }

                    int servicioId;
                    bool esNuevo = request.ServicioId == 0;

                    // Compatibilidad temporal. No representa la cobertura definitiva.
                    int cantidadLegada = request.Turnos.Max(x => x.CantidadGuardias);

                    var parametros = new
                    {
                        request.ServicioId,
                        request.ClienteId,
                        NombreServicio = request.NombreServicio.Trim(),
                        Descripcion = request.Descripcion?.Trim(),
                        request.TipoServicioId,
                        request.IdActividadServ,
                        Direccion = request.Direccion?.Trim(),
                        request.Latitud,
                        request.Longitud,
                        request.RadioEntradaMetros,
                        request.EsEventual,
                        CantidadEmpleadosRequeridos = cantidadLegada
                    };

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
                                sqlAlta, parametros, tx,
                                cancellationToken: ct));
                    }
                    else
                    {
                        const string sqlExiste = @"
SELECT COUNT(1)
FROM dbo.Servicio WITH (UPDLOCK, HOLDLOCK)
WHERE ServicioId = @ServicioId;";

                        int existe = await conn.ExecuteScalarAsync<int>(
                            new CommandDefinition(
                                sqlExiste,
                                new { request.ServicioId },
                                tx,
                                cancellationToken: ct));

                        if (existe == 0)
                            throw new KeyNotFoundException("Servicio no encontrado.");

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
WHERE ServicioId = @ServicioId;";

                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlActualizar, parametros, tx,
                                cancellationToken: ct));

                        servicioId = request.ServicioId;
                    }

                    // La nueva versión sustituye la configuración completa
                    // a partir de la fecha de vigencia solicitada.
                    DateTime fechaVigencia =
                        request.Horarios[0].FechaInicioVigencia.Date;

                    if (!esNuevo)
                    {
                        const string sqlCerrarHorarios = @"
UPDATE dbo.Servicios_Horarios
SET
    FechaFinVigencia =
        CASE
            WHEN FechaInicioVigencia < @FechaVigencia
                THEN DATEADD(DAY, -1, @FechaVigencia)
            ELSE FechaFinVigencia
        END,
    Estatus =
        CASE
            WHEN FechaInicioVigencia >= @FechaVigencia
                THEN 0
            ELSE Estatus
        END
WHERE ServicioId = @ServicioId
  AND Estatus = 1
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  );";

                        const string sqlCerrarTurnos = @"
UPDATE dbo.Servicios_Turnos
SET
    FechaFinVigencia =
        CASE
            WHEN FechaInicioVigencia < @FechaVigencia
                THEN DATEADD(DAY, -1, @FechaVigencia)
            ELSE FechaFinVigencia
        END,
    Estatus =
        CASE
            WHEN FechaInicioVigencia >= @FechaVigencia
                THEN 0
            ELSE Estatus
        END,
    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion
WHERE ServicioId = @ServicioId
  AND Estatus = 1
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  );";

                        var cierre = new
                        {
                            ServicioId = servicioId,
                            FechaVigencia = fechaVigencia,
                            UsuarioOperacion = usuarioOperacion
                        };

                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlCerrarHorarios, cierre, tx,
                                cancellationToken: ct));

                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlCerrarTurnos, cierre, tx,
                                cancellationToken: ct));
                    }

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

                    foreach (var horario in request.Horarios)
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
                                    FechaInicioVigencia = fechaVigencia
                                },
                                tx,
                                cancellationToken: ct));
                    }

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

                    foreach (var turno in request.Turnos)
                    {
                        await conn.ExecuteAsync(
                            new CommandDefinition(
                                sqlInsertarTurno,
                                new
                                {
                                    ServicioId = servicioId,
                                    NombreTurno = turno.NombreTurno.Trim(),
                                    turno.DiaSemana,
                                    turno.HoraEntrada,
                                    turno.HoraSalida,
                                    turno.CruzaDia,
                                    turno.DescansoMinutos,
                                    turno.CantidadGuardias,
                                    FechaInicioVigencia = fechaVigencia,
                                    UsuarioAlta = usuarioOperacion
                                },
                                tx,
                                cancellationToken: ct));
                    }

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
                }
                catch
                {
                    tx.Rollback();
                    throw;
                }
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
            catch (Exception ex)
            {
                response.isSuccess = false;
                response.code = 500;
                response.message = "Error al registrar o actualizar el servicio.";
                response.desc = ex.Message;
                response.data = null;
            }

            return response;
        }

        #endregion


        #region OBTENER SERVICIOS

        public async Task<ResponseModel<List<ListadoServicioResponse>>> ObtenerServiciosAsync(CancellationToken ct)
        {
            ResponseModel<List<ListadoServicioResponse>> response = new ResponseModel<List<ListadoServicioResponse>>();

            try
            {
                using var conn = new SqlConnection(_csCerberus);
                await conn.OpenAsync(ct);

                const string sql = @"
DECLARE @FechaActual DATE = CAST(SYSDATETIME() AS DATE);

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
        S.CantidadEmpleadosRequeridos,
        S.IdActividadServ,
        S.Direccion
    FROM dbo.Servicio S
),
HorariosOperativos AS
(
    SELECT
        SH.ServicioHorarioId,
        SH.ServicioId,
        SH.DiaSemana,
        DATEDIFF(SECOND, CAST('00:00:00' AS TIME), SH.HoraInicio) AS InicioSegundo,
        DATEDIFF(SECOND, CAST('00:00:00' AS TIME), SH.HoraFin)
            + CASE WHEN SH.CruzaDia = 1 THEN 86400 ELSE 0 END AS FinSegundo
    FROM dbo.Servicios_Horarios SH
    WHERE SH.Estatus = 1
      AND SH.FechaInicioVigencia <= @FechaActual
      AND
      (
          SH.FechaFinVigencia IS NULL
          OR SH.FechaFinVigencia >= @FechaActual
      )
),
EmpleadoBase AS
(
    SELECT
        SE.ServicioId,
        ISNULL(SE.EmpleadoCubiertoId, SE.EmpleadoId) AS EmpleadoCoberturaId,
        DATEDIFF(SECOND, CAST('00:00:00' AS TIME), SE.HoraEntrada) AS InicioSegundo,
        DATEDIFF(SECOND, CAST('00:00:00' AS TIME), SE.HoraSalida)
            + CASE WHEN SE.SalidaDiaSiguiente = 1 THEN 86400 ELSE 0 END AS FinSegundo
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
        EB.InicioSegundo + D.Desplazamiento AS InicioSegundo,
        EB.FinSegundo + D.Desplazamiento AS FinSegundo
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
        DATEDIFF(SECOND, CAST('00:00:00' AS TIME), SS.HoraEntrada) AS InicioSegundo,
        DATEDIFF(SECOND, CAST('00:00:00' AS TIME), SS.HoraSalida)
            + CASE WHEN SS.SalidaDiaSiguiente = 1 THEN 86400 ELSE 0 END AS FinSegundo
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
        SB.InicioSegundo + D.Desplazamiento AS InicioSegundo,
        SB.FinSegundo + D.Desplazamiento AS FinSegundo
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
        H.ServicioHorarioId,
        H.ServicioId,
        H.DiaSemana,
        H.InicioSegundo AS Punto
    FROM HorariosOperativos H

    UNION

    SELECT
        H.ServicioHorarioId,
        H.ServicioId,
        H.DiaSemana,
        H.FinSegundo
    FROM HorariosOperativos H

    UNION

    SELECT
        H.ServicioHorarioId,
        H.ServicioId,
        H.DiaSemana,
        EI.InicioSegundo
    FROM HorariosOperativos H
    INNER JOIN EmpleadoIntervalos EI
        ON EI.ServicioId = H.ServicioId
       AND EI.InicioSegundo > H.InicioSegundo
       AND EI.InicioSegundo < H.FinSegundo

    UNION

    SELECT
        H.ServicioHorarioId,
        H.ServicioId,
        H.DiaSemana,
        EI.FinSegundo
    FROM HorariosOperativos H
    INNER JOIN EmpleadoIntervalos EI
        ON EI.ServicioId = H.ServicioId
       AND EI.FinSegundo > H.InicioSegundo
       AND EI.FinSegundo < H.FinSegundo

    UNION

    SELECT
        H.ServicioHorarioId,
        H.ServicioId,
        H.DiaSemana,
        SI.InicioSegundo
    FROM HorariosOperativos H
    INNER JOIN SupervisorIntervalos SI
        ON SI.ServicioId = H.ServicioId
       AND SI.InicioSegundo > H.InicioSegundo
       AND SI.InicioSegundo < H.FinSegundo

    UNION

    SELECT
        H.ServicioHorarioId,
        H.ServicioId,
        H.DiaSemana,
        SI.FinSegundo
    FROM HorariosOperativos H
    INNER JOIN SupervisorIntervalos SI
        ON SI.ServicioId = H.ServicioId
       AND SI.FinSegundo > H.InicioSegundo
       AND SI.FinSegundo < H.FinSegundo
),
Segmentos AS
(
    SELECT
        P.ServicioHorarioId,
        P.ServicioId,
        P.DiaSemana,
        P.Punto AS InicioSegmento,
        LEAD(P.Punto) OVER
        (
            PARTITION BY P.ServicioHorarioId
            ORDER BY P.Punto
        ) AS FinSegmento
    FROM Puntos P
),
Evaluacion AS
(
    SELECT
        SEG.ServicioId,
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
            SELECT COUNT(DISTINCT EI.EmpleadoCoberturaId)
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
        ISNULL(MAX(E.FaltaSupervisor), 0) AS FaltaSupervisor,
        ISNULL(MAX(
            CASE
                WHEN E.CantidadCobertura < SB.CantidadEmpleadosRequeridos THEN 1
                ELSE 0
            END
        ), 0) AS FaltaCobertura,
        ISNULL(MAX(
            CASE
                WHEN E.CantidadCobertura > SB.CantidadEmpleadosRequeridos THEN 1
                ELSE 0
            END
        ), 0) AS ExcesoCobertura
    FROM ServiciosBase SB
    LEFT JOIN Evaluacion E
        ON E.ServicioId = SB.ServicioId
    GROUP BY
        SB.ServicioId,
        SB.CantidadEmpleadosRequeridos
),
EstatusOperativo AS
(
    SELECT
        I.ServicioId,
        CASE
            WHEN I.FaltaSupervisor + I.FaltaCobertura + I.ExcesoCobertura > 1 THEN 5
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
    ISNULL(TS.Clave, '') AS TipoServicioClave,
    ISNULL(TS.Nombre, '') AS TipoServicioNombre,
    S.CantidadEmpleadosRequeridos,
    S.IdActividadServ,
    S.Direccion,
    EO.EstatusOperativo,
    CASE EO.EstatusOperativo
        WHEN 1 THEN 'Ok'
        WHEN 2 THEN 'Falta Supervisor'
        WHEN 3 THEN 'Falta cobertura'
        WHEN 4 THEN 'Exceso de cobertura'
        WHEN 5 THEN 'Varias incidencias'
    END AS DesEstatusOp
FROM ServiciosBase S
LEFT JOIN dbo.CAT_TipoServicio TS
    ON TS.TipoServicioId = S.TipoServicioId
INNER JOIN EstatusOperativo EO
    ON EO.ServicioId = S.ServicioId
ORDER BY
    S.NombreServicio,
    S.ServicioId;";

                var result = await conn.QueryAsync<ListadoServicioResponse>(
                    new CommandDefinition(sql, cancellationToken: ct));

                response.isSuccess = true;
                response.code = 200;
                response.message = "Listado de servicios obtenido correctamente.";
                response.desc = null;
                response.data = result.ToList();
            }
            catch (Exception ex)
            {
                response.isSuccess = false;
                response.code = 500;
                response.message = "Error al obtener el listado de servicios";
                response.desc = ex.Message;
                response.data = null;
            }

            return response;
        }

        #endregion


        #region OBTENER SERVICIO

        public async Task<ResponseModel<ServicioResponse>> ObtenerServicioAsync(
            GetServicioRequest request,
            CancellationToken ct)
        {
            var response = new ResponseModel<ServicioResponse>();

            if (request == null || request.ServicioId <= 0)
            {
                response.isSuccess = false;
                response.code = 400;
                response.message = "Request inválido.";
                response.desc = "ServicioId es obligatorio.";
                return response;
            }

            try
            {
                using var conn = new SqlConnection(_csCerberus);
                await conn.OpenAsync(ct);

                const string sqlServicio = @"
SELECT TOP (1)
    S.ServicioId,
    S.ClienteId,
    S.NombreServicio,
    S.Descripcion,
    S.Estatus,
    S.FechaAlta,
    S.TipoServicioId,
    ISNULL(TS.Clave, '') AS TipoServicioClave,
    ISNULL(TS.Nombre, '') AS TipoServicioNombre,
    S.CantidadEmpleadosRequeridos,
    S.IdActividadServ,
    S.Direccion,
    S.Latitud,
    S.Longitud,
    S.RadioEntradaMetros,
    S.EsEventual
FROM dbo.Servicio S
LEFT JOIN dbo.CAT_TipoServicio TS
    ON TS.TipoServicioId = S.TipoServicioId
WHERE S.ServicioId = @ServicioId;";

                var servicio = await conn.QueryFirstOrDefaultAsync<ServicioResponse>(
                    new CommandDefinition(
                        sqlServicio,
                        new { request.ServicioId },
                        cancellationToken: ct));

                if (servicio == null)
                {
                    response.isSuccess = false;
                    response.code = 404;
                    response.message = "Servicio no encontrado.";
                    response.data = null;
                    return response;
                }

                const string sqlHorarios = @"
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
    DiaSemana,
    FechaInicioVigencia DESC,
    ServicioHorarioId DESC;";

                const string sqlTurnos = @"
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
    DiaSemana,
    FechaInicioVigencia DESC,
    HoraEntrada,
    ServicioTurnoId;";

                var parametros = new
                {
                    request.ServicioId,
                    request.IncluirHistorial,
                    FechaActual = DateTime.Today
                };

                var horarios = await conn.QueryAsync<ServicioHorarioResponse>(
                    new CommandDefinition(
                        sqlHorarios,
                        parametros,
                        cancellationToken: ct));

                var turnos = await conn.QueryAsync<ServicioTurnoResponse>(
                    new CommandDefinition(
                        sqlTurnos,
                        parametros,
                        cancellationToken: ct));

                servicio.Horarios = horarios.ToList();
                servicio.Turnos = turnos.ToList();

                response.isSuccess = true;
                response.code = 200;
                response.message = "Información del servicio obtenida correctamente.";
                response.desc = null;
                response.data = servicio;
            }
            catch (Exception ex)
            {
                response.isSuccess = false;
                response.code = 500;
                response.message = "Error al obtener la información del servicio.";
                response.desc = ex.Message;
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
                throw new ArgumentException("El request es obligatorio.");

            if (request.ServicioId < 0)
                throw new ArgumentException("ServicioId inválido.");

            if (request.ClienteId <= 0)
                throw new ArgumentException("ClienteId es obligatorio.");

            if (string.IsNullOrWhiteSpace(request.NombreServicio) ||
                request.NombreServicio.Trim().Length > 200)
                throw new ArgumentException("NombreServicio inválido.");

            if (request.Descripcion?.Length > 500)
                throw new ArgumentException("Descripción demasiado extensa.");

            if (request.TipoServicioId <= 0)
                throw new ArgumentException("TipoServicioId inválido.");

            if (request.IdActividadServ <= 0)
                throw new ArgumentException("IdActividadServ inválido.");

            if (!request.Latitud.HasValue ||
                !request.Longitud.HasValue ||
                !request.RadioEntradaMetros.HasValue)
                throw new ArgumentException(
                    "Latitud, longitud y radio de entrada son obligatorios.");

            if (request.Latitud < -90 || request.Latitud > 90)
                throw new ArgumentException("Latitud fuera de rango.");

            if (request.Longitud < -180 || request.Longitud > 180)
                throw new ArgumentException("Longitud fuera de rango.");

            if (request.RadioEntradaMetros <= 0)
                throw new ArgumentException("El radio de entrada debe ser positivo.");

            if (request.Horarios == null || request.Horarios.Count == 0)
                throw new ArgumentException(
                    "El servicio debe tener horarios de operación.");

            if (request.Turnos == null || request.Turnos.Count == 0)
                throw new ArgumentException(
                    "El servicio debe tener turnos configurados.");

            var advertencias = new List<string>();
            var hoy = DateTime.Today;

            DateTime fechaVigencia =
                request.Horarios[0].FechaInicioVigencia.Date;

            if (fechaVigencia < hoy)
                throw new ArgumentException(
                    "La nueva configuración no puede iniciar en una fecha pasada.");

            if (request.Horarios.Any(x =>
                x.FechaInicioVigencia.Date != fechaVigencia))
                throw new ArgumentException(
                    "Todos los horarios deben tener la misma fecha de vigencia.");

            if (request.Turnos.Any(x =>
                x.FechaInicioVigencia.Date != fechaVigencia))
                throw new ArgumentException(
                    "Los turnos deben tener la misma fecha de vigencia que los horarios.");

            if (request.Horarios.Any(x =>
                x.DiaSemana < 1 || x.DiaSemana > 7))
                throw new ArgumentException(
                    "Los días operativos deben estar entre 1 y 7.");

            if (request.Horarios
                .GroupBy(x => x.DiaSemana)
                .Any(x => x.Count() > 1))
                throw new ArgumentException(
                    "No se permite más de un horario operativo por día.");

            if (request.Turnos.Any(x =>
                x.DiaSemana < 1 || x.DiaSemana > 7))
                throw new ArgumentException(
                    "Los días de los turnos deben estar entre 1 y 7.");

            foreach (var horario in request.Horarios)
            {
                ValidarHora(
                    horario.HoraInicio,
                    horario.HoraFin,
                    horario.CruzaDia,
                    $"Horario del día {horario.DiaSemana}");
            }

            foreach (var turno in request.Turnos)
            {
                if (string.IsNullOrWhiteSpace(turno.NombreTurno) ||
                    turno.NombreTurno.Trim().Length > 100)
                    throw new ArgumentException(
                        $"Nombre de turno inválido para el día {turno.DiaSemana}.");

                if (turno.DescansoMinutos < 0)
                    throw new ArgumentException(
                        $"Descanso inválido para {turno.NombreTurno}.");

                if (turno.CantidadGuardias <= 0)
                    throw new ArgumentException(
                        $"Cantidad de guardias inválida para {turno.NombreTurno}.");

                ValidarHora(
                    turno.HoraEntrada,
                    turno.HoraSalida,
                    turno.CruzaDia,
                    $"Turno {turno.NombreTurno}");
            }

            foreach (var grupo in request.Turnos.GroupBy(x => x.DiaSemana))
            {
                if (!request.Horarios.Any(x => x.DiaSemana == grupo.Key))
                    throw new ArgumentException(
                        $"Hay turnos en el día {grupo.Key}, pero el servicio no opera ese día.");
            }

            foreach (var horario in request.Horarios)
            {
                int inicioOperacion = (int)horario.HoraInicio.TotalMinutes;
                int finOperacion = (int)horario.HoraFin.TotalMinutes
                    + (horario.CruzaDia ? 1440 : 0);

                var turnos = request.Turnos
                    .Where(x => x.DiaSemana == horario.DiaSemana)
                    .Select(x => new
                    {
                        Turno = x,
                        Inicio = (int)x.HoraEntrada.TotalMinutes,
                        Fin = (int)x.HoraSalida.TotalMinutes
                            + (x.CruzaDia ? 1440 : 0)
                    })
                    .OrderBy(x => x.Inicio)
                    .ThenBy(x => x.Fin)
                    .ToList();

                if (turnos.Count == 0)
                    throw new ArgumentException(
                        $"No hay turnos para el día {horario.DiaSemana}.");

                // Se permite registrar un turno iniciado después
                // de medianoche dentro de una operación que cruza día.
                var intervalos = turnos
                    .Select(x =>
                    {
                        int inicio = x.Inicio;
                        int fin = x.Fin;

                        if (horario.CruzaDia &&
                            inicio < inicioOperacion)
                        {
                            inicio += 1440;
                            fin += 1440;
                        }

                        return new
                        {
                            x.Turno,
                            Inicio = inicio,
                            Fin = fin
                        };
                    })
                    .OrderBy(x => x.Inicio)
                    .ToList();

                int cursor = inicioOperacion;

                foreach (var intervalo in intervalos)
                {
                    if (intervalo.Inicio < cursor)
                        throw new ArgumentException(
                            $"Existen turnos simultáneos el día {horario.DiaSemana}.");

                    if (intervalo.Inicio > cursor)
                        throw new ArgumentException(
                            $"Existe un hueco de cobertura el día {horario.DiaSemana}.");

                    if (intervalo.Fin > finOperacion)
                        throw new ArgumentException(
                            $"Un turno excede el horario operativo del día {horario.DiaSemana}.");

                    cursor = intervalo.Fin;
                }

                if (cursor != finOperacion)
                    throw new ArgumentException(
                        $"Los turnos no cubren completamente el día {horario.DiaSemana}.");

                int duracionMaxima = intervalos.Max(x => x.Fin - x.Inicio);

                foreach (var intervalo in intervalos)
                {
                    int duracion = intervalo.Fin - intervalo.Inicio;

                    if (duracion < duracionMaxima)
                    {
                        advertencias.Add(
                            $"Día {horario.DiaSemana}: el turno " +
                            $"'{intervalo.Turno.NombreTurno}' tiene " +
                            $"{duracion} minutos frente a " +
                            $"{duracionMaxima} minutos del turno más largo. " +
                            "Se permite la configuración con jornada reducida.");
                    }
                }
            }

            return advertencias;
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

            if (entrada.Seconds != 0 ||
                salida.Seconds != 0 ||
                entrada.Milliseconds != 0 ||
                salida.Milliseconds != 0)
            {
                throw new ArgumentException(
                    $"{descripcion}: los horarios deben expresarse en minutos completos.");
            }

            if (!cruzaDia && salida <= entrada)
                throw new ArgumentException(
                    $"{descripcion}: la salida debe ser posterior a la entrada.");

            if (cruzaDia && salida > entrada)
                throw new ArgumentException(
                    $"{descripcion}: CruzaDia no coincide con las horas.");

            int duracion =
                (int)(salida - entrada).TotalMinutes
                + (cruzaDia ? 1440 : 0);

            if (duracion <= 0 || duracion > 1440)
                throw new ArgumentException(
                    $"{descripcion}: duración fuera del rango de 1 a 1440 minutos.");
        }

        #endregion

    }
}