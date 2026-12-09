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
    Es24Horas,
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
    @Es24Horas,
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
                                    horario.Es24Horas,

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
    Es24Horas,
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
    @Es24Horas,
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
                                    turno.Es24Horas,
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


                    #region DETECTAR TRANSICIONES NOCTURNAS

                    if (!esNuevo)
                    {
                        const string sqlTransiciones = @"
;WITH IntervalosProtegidos AS
(
    SELECT
        E.Tipo,
        E.RegistroId,
        E.Nombre,
        E.InicioOriginal,
        E.FinOriginal,
        E.InicioEfectivo,
        E.FinEfectivo,
        E.CantidadGuardias

    FROM dbo.FN_Servicio_IntervalosEfectivos
    (
        @ServicioId,
        @FechaVigencia
    ) E

    WHERE E.ProvieneDiaAnterior = 1
),
NuevosIntervalos AS
(
    SELECT
        CAST('HORARIO' AS VARCHAR(10))
            COLLATE DATABASE_DEFAULT AS Tipo,

        CAST(H.ServicioHorarioId AS BIGINT)
            AS RegistroId,

        CAST(NULL AS NVARCHAR(100))
            COLLATE DATABASE_DEFAULT AS Nombre,

        H.HoraInicio AS HoraEntrada,
        H.HoraFin AS HoraSalida,
        H.CruzaDia

    FROM dbo.Servicios_Horarios H

    WHERE H.ServicioId = @ServicioId
      AND H.Estatus = 1
      AND H.FechaInicioVigencia = @FechaVigencia
      AND H.DiaSemana = @DiaSemana

    UNION ALL

    SELECT
        CAST('TURNO' AS VARCHAR(10))
            COLLATE DATABASE_DEFAULT,

        CAST(T.ServicioTurnoId AS BIGINT),

        CAST(T.NombreTurno AS NVARCHAR(100))
            COLLATE DATABASE_DEFAULT,

        T.HoraEntrada,
        T.HoraSalida,
        T.CruzaDia

    FROM dbo.Servicios_Turnos T

    WHERE T.ServicioId = @ServicioId
      AND T.Estatus = 1
      AND T.FechaInicioVigencia = @FechaVigencia
      AND T.DiaSemana = @DiaSemana
),
NuevosIntervalosReales AS
(
    SELECT
        N.*,

        DATEADD(
            DAY,
            DATEDIFF(
                DAY,
                CONVERT(DATE, '19000101', 112),
                @FechaVigencia
            ),
            CAST(N.HoraEntrada AS DATETIME2(7))
        ) AS InicioOriginal,

        DATEADD(
            DAY,
            DATEDIFF(
                DAY,
                CONVERT(DATE, '19000101', 112),
                @FechaVigencia
            )
            + CASE
                WHEN N.CruzaDia = 1 THEN 1
                ELSE 0
              END,
            CAST(N.HoraSalida AS DATETIME2(7))
        ) AS FinOriginal

    FROM NuevosIntervalos N
),
Conflictos AS
(
    SELECT
        N.Tipo,

        P.RegistroId AS RegistroAnteriorId,
        P.Nombre AS NombreAnterior,

        N.RegistroId AS RegistroNuevoId,
        N.Nombre AS NombreNuevo,

        P.CantidadGuardias,

        CASE
            WHEN P.InicioEfectivo > N.InicioOriginal
                THEN P.InicioEfectivo
            ELSE N.InicioOriginal
        END AS InicioConflicto,

        CASE
            WHEN P.FinEfectivo < N.FinOriginal
                THEN P.FinEfectivo
            ELSE N.FinOriginal
        END AS FinConflicto

    FROM NuevosIntervalosReales N

    INNER JOIN IntervalosProtegidos P
        ON P.Tipo = N.Tipo
       AND P.InicioEfectivo < N.FinOriginal
       AND P.FinEfectivo > N.InicioOriginal
)
SELECT
    CASE
        WHEN Tipo = 'TURNO'
        THEN CONCAT(
            N'Transición nocturna: el turno anterior ',
            N'''',
            NombreAnterior,
            N''' (ID ',
            RegistroAnteriorId,
            N') conserva prioridad sobre el turno nuevo ',
            N'''',
            NombreNuevo,
            N''' (ID ',
            RegistroNuevoId,
            N') desde ',
            CONVERT(VARCHAR(19), InicioConflicto, 120),
            N' hasta ',
            CONVERT(VARCHAR(19), FinConflicto, 120),
            N'. Se conservan ',
            CantidadGuardias,
            N' guardias requeridos durante este intervalo.'
        )

        ELSE CONCAT(
            N'Transición nocturna: el horario anterior ID ',
            RegistroAnteriorId,
            N' conserva prioridad sobre el horario nuevo ID ',
            RegistroNuevoId,
            N' desde ',
            CONVERT(VARCHAR(19), InicioConflicto, 120),
            N' hasta ',
            CONVERT(VARCHAR(19), FinConflicto, 120),
            N'.'
        )
    END AS Advertencia

FROM Conflictos

WHERE FinConflicto > InicioConflicto

ORDER BY
    CASE WHEN Tipo = 'HORARIO' THEN 0 ELSE 1 END,
    InicioConflicto,
    RegistroAnteriorId,
    RegistroNuevoId;";

                        // Convertir DayOfWeek al esquema:
                        // lunes = 1, domingo = 7.

                        int diaSemana =
                            ((int)fechaVigencia.DayOfWeek + 6) % 7 + 1;

                        var advertenciasTransicion =
                            await conn.QueryAsync<string>(
                                new CommandDefinition(
                                    sqlTransiciones,
                                    new
                                    {
                                        ServicioId = servicioId,
                                        FechaVigencia = fechaVigencia,
                                        DiaSemana = diaSemana
                                    },
                                    tx,
                                    cancellationToken: ct));

                        foreach (string advertencia
                            in advertenciasTransicion)
                        {
                            advertencias.Add(advertencia);
                        }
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

                response.message =
                    "Configuración de servicio inválida.";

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

                response.message =
                    "Error de base de datos al guardar el servicio.";

                response.desc = null;
                response.data = null;
            }
            catch (Exception)
            {
                response.isSuccess = false;
                response.code = 500;

                response.message =
                    "Error al registrar o actualizar el servicio.";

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

;WITH ServiciosBase AS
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
        S.Direccion,

        ISNULL(
            S.CantidadEmpleadosRequeridos,
            0
        ) AS CantidadLegada

    FROM dbo.Servicio S
),
HorariosVigentes AS
(
    SELECT
        H.ServicioId,
        H.ServicioHorarioId

    FROM dbo.Servicios_Horarios H

    WHERE H.Estatus = 1
      AND H.FechaInicioVigencia <= @FechaActual
      AND
      (
          H.FechaFinVigencia IS NULL
          OR H.FechaFinVigencia >= @FechaActual
      )
),
TurnosVigentes AS
(
    SELECT
        T.ServicioId,
        T.ServicioTurnoId,
        T.CantidadGuardias

    FROM dbo.Servicios_Turnos T

    WHERE T.Estatus = 1
      AND T.FechaInicioVigencia <= @FechaActual
      AND
      (
          T.FechaFinVigencia IS NULL
          OR T.FechaFinVigencia >= @FechaActual
      )
),
CoberturaBase AS
(
    SELECT
        T.ServicioId,

        MAX(T.CantidadGuardias)
            AS CantidadEmpleadosRequeridos

    FROM TurnosVigentes T

    GROUP BY T.ServicioId

    UNION ALL

    SELECT
        S.ServicioId,

        S.CantidadLegada

    FROM ServiciosBase S

    WHERE EXISTS
    (
        SELECT 1
        FROM HorariosVigentes H
        WHERE H.ServicioId = S.ServicioId
    )

    AND NOT EXISTS
    (
        SELECT 1
        FROM TurnosVigentes T
        WHERE T.ServicioId = S.ServicioId
    )
),
IntervalosEfectivos AS
(
    SELECT
        S.ServicioId,
        E.Tipo,
        E.RegistroId,
        E.FechaOperativa,
        E.FechaInicioVigencia,
        E.FechaFinVigencia,
        E.InicioOriginal,
        E.FinOriginal,
        E.InicioEfectivo,
        E.FinEfectivo,
        E.CantidadGuardias,
        E.ProvieneDiaAnterior,
        E.InicioDiferido,

        S.CantidadLegada

    FROM ServiciosBase S

    CROSS APPLY
        dbo.FN_Servicio_IntervalosEfectivos
        (
            S.ServicioId,
            @FechaActual
        ) E

    WHERE S.Estatus = 1
),
IntervalosRequeridosBase AS
(
    SELECT
        E.ServicioId,
        E.Tipo,
        E.RegistroId,
        E.FechaOperativa,
        E.InicioEfectivo,
        E.FinEfectivo,

        E.CantidadGuardias

    FROM IntervalosEfectivos E

    WHERE E.Tipo = 'TURNO'

    UNION ALL

    SELECT
        E.ServicioId,
        E.Tipo,
        E.RegistroId,
        E.FechaOperativa,
        E.InicioEfectivo,
        E.FinEfectivo,

        E.CantidadLegada AS CantidadGuardias

    FROM IntervalosEfectivos E

    WHERE E.Tipo = 'HORARIO'

      AND NOT EXISTS
      (
          SELECT 1

          FROM dbo.Servicios_Turnos T

          WHERE T.ServicioId = E.ServicioId
            AND T.Estatus = 1

            AND T.FechaInicioVigencia <= E.FechaOperativa

            AND
            (
                T.FechaFinVigencia IS NULL
                OR T.FechaFinVigencia >= E.FechaOperativa
            )
      )
),
IntervalosRequeridos AS
(
    SELECT
        ROW_NUMBER() OVER
        (
            ORDER BY
                I.ServicioId,
                I.InicioEfectivo,
                I.FinEfectivo,
                I.Tipo,
                I.RegistroId,
                I.FechaOperativa
        ) AS IntervaloId,

        I.ServicioId,
        I.Tipo,
        I.RegistroId,
        I.CantidadGuardias,
        I.InicioEfectivo,
        I.FinEfectivo

    FROM IntervalosRequeridosBase I

    WHERE I.FinEfectivo > I.InicioEfectivo
),
CoberturaDia AS
(
    SELECT
        ServicioId,

        MAX(CantidadGuardias)
            AS CantidadGuardiasRequeridosDia

    FROM IntervalosRequeridos

    GROUP BY ServicioId
),
OperacionDia AS
(
    SELECT
        ServicioId,

        CAST(1 AS BIT)
            AS TieneOperacionDia,

        CAST(
            MAX
            (
                CASE
                    WHEN InicioDiferido = 1
                        THEN 1

                    WHEN ProvieneDiaAnterior = 1
                     AND FechaFinVigencia = FechaOperativa
                        THEN 1

                    ELSE 0
                END
            )
            AS BIT
        ) AS TieneTransicionNocturna

    FROM IntervalosEfectivos

    GROUP BY ServicioId
),

-- ============================================
-- ASIGNACIONES DE PERSONAL
-- Evaluación provisional hasta el Punto 2.
-- ============================================

FechasAsignacion AS
(
    SELECT
        DATEADD(
            DAY,
            -1,
            CAST(@FechaActual AS DATE)
        ) AS FechaOperativa

    UNION ALL

    SELECT
        CAST(@FechaActual AS DATE)
),
EmpleadoIntervalos AS
(
    SELECT
        SE.ServicioId,

        ISNULL(
            SE.EmpleadoCubiertoId,
            SE.EmpleadoId
        ) AS EmpleadoCoberturaId,

        DATEADD(
            DAY,
            DATEDIFF(
                DAY,
                CONVERT(DATE, '19000101', 112),
                F.FechaOperativa
            ),
            CAST(SE.HoraEntrada AS DATETIME2(7))
        ) AS InicioIntervalo,

        DATEADD(
            DAY,
            DATEDIFF(
                DAY,
                CONVERT(DATE, '19000101', 112),
                F.FechaOperativa
            )
            + CASE
                WHEN SE.SalidaDiaSiguiente = 1
                    THEN 1
                ELSE 0
              END,

            CAST(SE.HoraSalida AS DATETIME2(7))
        ) AS FinIntervalo

    FROM dbo.ServicioEmpleado SE

    CROSS JOIN FechasAsignacion F

    WHERE CAST(SE.FechaInicio AS DATE) <= F.FechaOperativa

      AND
      (
          SE.FechaFin IS NULL
          OR CAST(SE.FechaFin AS DATE) >= F.FechaOperativa
      )
),
SupervisorIntervalos AS
(
    SELECT
        SS.ServicioId,
        SS.SupervisorEmpleadoId,

        DATEADD(
            DAY,
            DATEDIFF(
                DAY,
                CONVERT(DATE, '19000101', 112),
                F.FechaOperativa
            ),
            CAST(SS.HoraEntrada AS DATETIME2(7))
        ) AS InicioIntervalo,

        DATEADD(
            DAY,
            DATEDIFF(
                DAY,
                CONVERT(DATE, '19000101', 112),
                F.FechaOperativa
            )
            + CASE
                WHEN SS.SalidaDiaSiguiente = 1
                    THEN 1
                ELSE 0
              END,

            CAST(SS.HoraSalida AS DATETIME2(7))
        ) AS FinIntervalo

    FROM dbo.ServicioSupervisor SS

    CROSS JOIN FechasAsignacion F

    WHERE CAST(SS.FechaInicio AS DATE) <= F.FechaOperativa

      AND
      (
          SS.FechaFin IS NULL
          OR CAST(SS.FechaFin AS DATE) >= F.FechaOperativa
      )
),

-- ============================================
-- SEGMENTACIÓN DE INTERVALOS EFECTIVOS
-- ============================================

Puntos AS
(
    SELECT
        I.IntervaloId,
        I.ServicioId,
        I.CantidadGuardias,
        I.InicioEfectivo AS Punto

    FROM IntervalosRequeridos I

    UNION

    SELECT
        I.IntervaloId,
        I.ServicioId,
        I.CantidadGuardias,
        I.FinEfectivo

    FROM IntervalosRequeridos I

    UNION

    SELECT
        I.IntervaloId,
        I.ServicioId,
        I.CantidadGuardias,
        E.InicioIntervalo

    FROM IntervalosRequeridos I

    INNER JOIN EmpleadoIntervalos E
        ON E.ServicioId = I.ServicioId
       AND E.InicioIntervalo > I.InicioEfectivo
       AND E.InicioIntervalo < I.FinEfectivo

    WHERE E.FinIntervalo > E.InicioIntervalo

    UNION

    SELECT
        I.IntervaloId,
        I.ServicioId,
        I.CantidadGuardias,
        E.FinIntervalo

    FROM IntervalosRequeridos I

    INNER JOIN EmpleadoIntervalos E
        ON E.ServicioId = I.ServicioId
       AND E.FinIntervalo > I.InicioEfectivo
       AND E.FinIntervalo < I.FinEfectivo

    WHERE E.FinIntervalo > E.InicioIntervalo

    UNION

    SELECT
        I.IntervaloId,
        I.ServicioId,
        I.CantidadGuardias,
        S.InicioIntervalo

    FROM IntervalosRequeridos I

    INNER JOIN SupervisorIntervalos S
        ON S.ServicioId = I.ServicioId
       AND S.InicioIntervalo > I.InicioEfectivo
       AND S.InicioIntervalo < I.FinEfectivo

    WHERE S.FinIntervalo > S.InicioIntervalo

    UNION

    SELECT
        I.IntervaloId,
        I.ServicioId,
        I.CantidadGuardias,
        S.FinIntervalo

    FROM IntervalosRequeridos I

    INNER JOIN SupervisorIntervalos S
        ON S.ServicioId = I.ServicioId
       AND S.FinIntervalo > I.InicioEfectivo
       AND S.FinIntervalo < I.FinEfectivo

    WHERE S.FinIntervalo > S.InicioIntervalo
),
Segmentos AS
(
    SELECT
        P.IntervaloId,
        P.ServicioId,
        P.CantidadGuardias,

        P.Punto AS InicioSegmento,

        LEAD(P.Punto) OVER
        (
            PARTITION BY P.IntervaloId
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

                  AND SI.InicioIntervalo <= SEG.InicioSegmento

                  AND SI.FinIntervalo >= SEG.FinSegmento
            )
            THEN 0
            ELSE 1
        END AS FaltaSupervisor,

        (
            SELECT
                COUNT(
                    DISTINCT EI.EmpleadoCoberturaId
                )

            FROM EmpleadoIntervalos EI

            WHERE EI.ServicioId = SEG.ServicioId

              AND EI.InicioIntervalo <= SEG.InicioSegmento

              AND EI.FinIntervalo >= SEG.FinSegmento

        ) AS CantidadCobertura

    FROM Segmentos SEG

    WHERE SEG.FinSegmento IS NOT NULL

      AND SEG.FinSegmento > SEG.InicioSegmento
),
Incidencias AS
(
    SELECT
        S.ServicioId,

        ISNULL(
            MAX(E.FaltaSupervisor),
            0
        ) AS FaltaSupervisor,

        ISNULL(
            MAX
            (
                CASE
                    WHEN E.CantidadCobertura <
                         E.CantidadGuardias
                        THEN 1
                    ELSE 0
                END
            ),
            0
        ) AS FaltaCobertura,

        ISNULL(
            MAX
            (
                CASE
                    WHEN E.CantidadCobertura >
                         E.CantidadGuardias
                        THEN 1
                    ELSE 0
                END
            ),
            0
        ) AS ExcesoCobertura

    FROM ServiciosBase S

    LEFT JOIN Evaluacion E
        ON E.ServicioId = S.ServicioId

    GROUP BY S.ServicioId
),
EstatusOperativo AS
(
    SELECT
        S.ServicioId,

        CASE
            WHEN S.Estatus = 0
                THEN 6

            WHEN CB.ServicioId IS NULL
             AND OD.ServicioId IS NULL
                THEN 7

            WHEN OD.ServicioId IS NULL
                THEN 8

            WHEN I.FaltaSupervisor +
                 I.FaltaCobertura +
                 I.ExcesoCobertura > 1
                THEN 5

            WHEN I.FaltaSupervisor = 1
                THEN 2

            WHEN I.FaltaCobertura = 1
                THEN 3

            WHEN I.ExcesoCobertura = 1
                THEN 4

            ELSE 1
        END AS EstatusOperativo

    FROM ServiciosBase S

    LEFT JOIN CoberturaBase CB
        ON CB.ServicioId = S.ServicioId

    LEFT JOIN OperacionDia OD
        ON OD.ServicioId = S.ServicioId

    INNER JOIN Incidencias I
        ON I.ServicioId = S.ServicioId
)

-- ============================================
-- RESULTADO FINAL
-- ============================================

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

    ISNULL(
        CB.CantidadEmpleadosRequeridos,
        0
    ) AS CantidadEmpleadosRequeridos,

    S.IdActividadServ,
    S.Direccion,

    EO.EstatusOperativo,

    CASE EO.EstatusOperativo
        WHEN 1 THEN 'Ok'
        WHEN 2 THEN 'Falta Supervisor'
        WHEN 3 THEN 'Falta cobertura'
        WHEN 4 THEN 'Exceso de cobertura'
        WHEN 5 THEN 'Varias incidencias'
        WHEN 6 THEN 'Servicio inactivo'
        WHEN 7 THEN 'Sin configuracion vigente'
        WHEN 8 THEN 'Sin operacion programada para hoy'
    END AS DesEstatusOp,

    @FechaActual AS FechaConsultaEfectiva,

    ISNULL(
        CD.CantidadGuardiasRequeridosDia,
        0
    ) AS CantidadGuardiasRequeridosDia,

    CAST(
        ISNULL(OD.TieneOperacionDia, 0)
        AS BIT
    ) AS TieneOperacionDia,

    CAST(
        ISNULL(OD.TieneTransicionNocturna, 0)
        AS BIT
    ) AS TieneTransicionNocturna

FROM ServiciosBase S

LEFT JOIN dbo.CAT_TipoServicio TS
    ON TS.TipoServicioId = S.TipoServicioId

LEFT JOIN CoberturaBase CB
    ON CB.ServicioId = S.ServicioId

LEFT JOIN CoberturaDia CD
    ON CD.ServicioId = S.ServicioId

LEFT JOIN OperacionDia OD
    ON OD.ServicioId = S.ServicioId

INNER JOIN EstatusOperativo EO
    ON EO.ServicioId = S.ServicioId

ORDER BY
    S.NombreServicio,
    S.ServicioId;";

                var parametros = new
                {
                    FechaActual = DateTime.Today
                };

                using var tx = conn.BeginTransaction(
                    System.Data.IsolationLevel.Serializable);

                var result =
                    (await conn.QueryAsync<ListadoServicioResponse>(
                        new CommandDefinition(
                            sql,
                            parametros,
                            transaction: tx,
                            cancellationToken: ct)))
                    .ToList();

                tx.Commit();

                response.isSuccess = true;
                response.code = 200;

                response.message =
                    "Listado de servicios obtenido correctamente.";

                response.desc = null;
                response.data = result;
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
                DateTime fechaConsulta =
                    (request.FechaConsulta ?? DateTime.Today).Date;

                if (fechaConsulta <= DateTime.MinValue.Date ||
                    fechaConsulta >= DateTime.MaxValue.Date)
                {
                    throw new ArgumentException(
                        "La fecha de consulta se encuentra fuera del rango permitido.");
                }

                using var conn = new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                var parametros = new
                {
                    request.ServicioId,
                    request.IncluirHistorial,
                    FechaActual = fechaConsulta
                };

                const string sql = @"

-- ============================================
-- DATOS GENERALES DEL SERVICIO
-- ============================================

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

    CASE
        WHEN CB.CantidadEmpleadosRequeridos IS NOT NULL
            THEN CB.CantidadEmpleadosRequeridos

        WHEN HB.TotalHorarios > 0
            THEN ISNULL(S.CantidadEmpleadosRequeridos, 0)

        ELSE 0
    END AS CantidadEmpleadosRequeridos,

    S.IdActividadServ,
    S.Direccion,
    S.Latitud,
    S.Longitud,
    S.RadioEntradaMetros,
    S.EsEventual,

    @FechaActual AS FechaConsultaEfectiva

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

OUTER APPLY
(
    SELECT
        COUNT(*) AS TotalHorarios

    FROM dbo.Servicios_Horarios SH

    WHERE SH.ServicioId = S.ServicioId
      AND SH.Estatus = 1
      AND SH.FechaInicioVigencia <= @FechaActual
      AND
      (
          SH.FechaFinVigencia IS NULL
          OR SH.FechaFinVigencia >= @FechaActual
      )
) HB

WHERE S.ServicioId = @ServicioId;


-- ============================================
-- HORARIOS OPERATIVOS CONFIGURADOS
-- ============================================

SELECT
    ServicioHorarioId,
    ServicioId,
    DiaSemana,
    HoraInicio,
    HoraFin,
    CruzaDia,
    Es24Horas,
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


-- ============================================
-- TURNOS CONFIGURADOS
-- ============================================

SELECT
    ServicioTurnoId,
    ServicioId,
    NombreTurno,
    DiaSemana,
    HoraEntrada,
    HoraSalida,
    CruzaDia,
    Es24Horas,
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
    ServicioTurnoId;


-- ============================================
-- INTERVALOS EFECTIVOS
-- ============================================

SELECT
    E.Tipo,
    E.ServicioId,
    E.RegistroId,
    E.Nombre,
    E.FechaOperativa,
    E.CruzaDia,
    E.Es24Horas,

    CASE
        WHEN E.Tipo = 'TURNO'
            THEN E.CantidadGuardias

        WHEN E.Tipo = 'HORARIO'
         AND NOT EXISTS
         (
             SELECT 1
             FROM dbo.Servicios_Turnos T
             WHERE T.ServicioId = E.ServicioId
               AND T.Estatus = 1
               AND T.FechaInicioVigencia <= E.FechaOperativa
               AND
               (
                   T.FechaFinVigencia IS NULL
                   OR T.FechaFinVigencia >= E.FechaOperativa
               )
         )
            THEN ISNULL(S.CantidadEmpleadosRequeridos, 0)

        ELSE NULL
    END AS CantidadGuardias,

    E.FechaInicioVigencia,
    E.FechaFinVigencia,
    E.InicioOriginal,
    E.FinOriginal,
    E.InicioEfectivo,
    E.FinEfectivo,
    E.DuracionEfectivaMinutos,
    E.ProvieneDiaAnterior,
    E.InicioDiferido

FROM dbo.FN_Servicio_IntervalosEfectivos
(
    @ServicioId,
    @FechaActual
) E

INNER JOIN dbo.Servicio S
    ON S.ServicioId = E.ServicioId

WHERE S.Estatus = 1

ORDER BY
    E.InicioEfectivo,
    E.Tipo,
    E.RegistroId;";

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

                    var intervalosEfectivos =
                        (await result
                            .ReadAsync<ServicioIntervaloEfectivoResponse>())
                            .ToList();

                    if (servicio != null)
                    {
                        servicio.Horarios = horarios;

                        servicio.Turnos = turnos;

                        servicio.HorariosEfectivos =
                            intervalosEfectivos
                                .Where(x => x.Tipo == "HORARIO")
                                .OrderBy(x => x.InicioEfectivo)
                                .ToList();

                        servicio.TurnosEfectivos =
                            intervalosEfectivos
                                .Where(x => x.Tipo == "TURNO")
                                .OrderBy(x => x.InicioEfectivo)
                                .ToList();

                        servicio.CantidadGuardiasRequeridosDia =
                            intervalosEfectivos
                                .Where(x => x.CantidadGuardias.HasValue)
                                .Select(x => x.CantidadGuardias!.Value)
                                .DefaultIfEmpty(0)
                                .Max();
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
            catch (ArgumentException ex)
            {
                response.isSuccess = false;
                response.code = 400;

                response.message =
                    "Request inválido.";

                response.desc = ex.Message;
                response.data = null;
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

        private const int MinutosDia = 1440;
        private const int MinutosSemana = 10080;

        private static List<string> ValidarConfiguracion(
            CommitServicioRequest request)
        {
            #region VALIDAR DATOS GENERALES

            ArgumentNullException.ThrowIfNull(request);

            if (request.ServicioId < 0)
                throw new ArgumentException("ServicioId inválido.");

            if (request.ClienteId <= 0)
                throw new ArgumentException("ClienteId inválido.");

            if (string.IsNullOrWhiteSpace(request.NombreServicio) ||
                request.NombreServicio.Trim().Length > 200)
            {
                throw new ArgumentException(
                    "NombreServicio inválido.");
            }

            if (request.Descripcion?.Length > 500)
            {
                throw new ArgumentException(
                    "La descripción excede los 500 caracteres.");
            }

            if (request.TipoServicioId <= 0)
                throw new ArgumentException("TipoServicioId inválido.");

            if (request.IdActividadServ <= 0)
                throw new ArgumentException("IdActividadServ inválido.");

            #endregion

            #region VALIDAR GEOLOCALIZACION

            if (!request.Latitud.HasValue ||
                !request.Longitud.HasValue ||
                !request.RadioEntradaMetros.HasValue)
            {
                throw new ArgumentException(
                    "Latitud, longitud y radio son obligatorios.");
            }

            if (request.Latitud < -90 ||
                request.Latitud > 90)
            {
                throw new ArgumentException(
                    "Latitud fuera de rango.");
            }

            if (request.Longitud < -180 ||
                request.Longitud > 180)
            {
                throw new ArgumentException(
                    "Longitud fuera de rango.");
            }

            if (request.RadioEntradaMetros <= 0)
            {
                throw new ArgumentException(
                    "El radio debe ser mayor a cero.");
            }

            #endregion

            #region VALIDAR COLECCIONES

            if (request.Horarios == null ||
                request.Horarios.Count == 0)
            {
                throw new ArgumentException(
                    "El servicio debe tener horarios operativos.");
            }

            if (request.Turnos == null ||
                request.Turnos.Count == 0)
            {
                throw new ArgumentException(
                    "El servicio debe tener turnos configurados.");
            }

            if (request.Horarios.Any(x => x == null))
            {
                throw new ArgumentException(
                    "Existen horarios inválidos.");
            }

            if (request.Turnos.Any(x => x == null))
            {
                throw new ArgumentException(
                    "Existen turnos inválidos.");
            }

            #endregion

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


        #region VALIDAR VIGENCIAS

        private static void ValidarVigencias(
            CommitServicioRequest request)
        {
            DateTime hoy = DateTime.Today;

            DateTime fechaVigencia =
                request.Horarios[0].FechaInicioVigencia.Date;

            bool esNuevo = request.ServicioId == 0;

            DateTime fechaMinima = esNuevo
                ? hoy
                : hoy.AddDays(1);

            if (fechaVigencia < fechaMinima)
            {
                throw new ArgumentException(
                    esNuevo
                        ? "La vigencia no puede iniciar en una fecha pasada."
                        : "Las modificaciones deben aplicar a partir del día siguiente.");
            }

            if (request.Horarios.Any(x =>
                x.FechaInicioVigencia.Date != fechaVigencia))
            {
                throw new ArgumentException(
                    "Todos los horarios deben compartir la misma vigencia.");
            }

            if (request.Turnos.Any(x =>
                x.FechaInicioVigencia.Date != fechaVigencia))
            {
                throw new ArgumentException(
                    "Todos los turnos deben compartir la vigencia de los horarios.");
            }
        }

        #endregion


        #region VALIDAR HORARIOS OPERATIVOS

        private static void ValidarHorariosOperativos(
            List<ServicioHorarioRequest> horarios)
        {
            foreach (var horario in horarios)
            {
                ValidarDiaSemana(
                    horario.DiaSemana,
                    "Horario operativo");

                ValidarHora(
                    horario.HoraInicio,
                    horario.HoraFin,
                    horario.CruzaDia,
                    horario.Es24Horas,
                    $"Horario del día {horario.DiaSemana}");
            }

            ValidarEmpalmesSemanales(
                horarios.Select(x => (
                    DiaSemana: x.DiaSemana,
                    Inicio: x.HoraInicio,
                    Fin: x.HoraFin,
                    CruzaDia: x.CruzaDia,
                    Descripcion:
                        $"Día {x.DiaSemana}: " +
                        $"{x.HoraInicio:hh\\:mm} - " +
                        $"{x.HoraFin:hh\\:mm}"
                )),
                "horarios operativos");
        }

        #endregion


        #region VALIDAR TURNOS

        private static void ValidarTurnos(
            List<ServicioTurnoRequest> turnos)
        {
            foreach (var turno in turnos)
            {
                if (string.IsNullOrWhiteSpace(turno.NombreTurno) ||
                    turno.NombreTurno.Trim().Length > 100)
                {
                    throw new ArgumentException(
                        "Nombre de turno inválido.");
                }

                ValidarDiaSemana(
                    turno.DiaSemana,
                    turno.NombreTurno);

                ValidarHora(
                    turno.HoraEntrada,
                    turno.HoraSalida,
                    turno.CruzaDia,
                    turno.Es24Horas,
                    turno.NombreTurno);

                if (turno.CantidadGuardias <= 0)
                {
                    throw new ArgumentException(
                        $"Cantidad de guardias inválida " +
                        $"para '{turno.NombreTurno}'.");
                }

                int duracion = ObtenerDuracionMinutos(
                    turno.HoraEntrada,
                    turno.HoraSalida,
                    turno.CruzaDia);

                if (turno.DescansoMinutos < 0 ||
                    turno.DescansoMinutos >= duracion)
                {
                    throw new ArgumentException(
                        $"Descanso inválido para " +
                        $"'{turno.NombreTurno}'.");
                }
            }

            ValidarEmpalmesSemanales(
                turnos.Select(x => (
                    DiaSemana: x.DiaSemana,
                    Inicio: x.HoraEntrada,
                    Fin: x.HoraSalida,
                    CruzaDia: x.CruzaDia,
                    Descripcion: x.NombreTurno
                )),
                "turnos");
        }

        #endregion


        #region VALIDAR EMPALMES SEMANALES

        private static void ValidarEmpalmesSemanales(
            IEnumerable<(
                byte DiaSemana,
                TimeSpan Inicio,
                TimeSpan Fin,
                bool CruzaDia,
                string Descripcion)> elementos,
            string tipo)
        {
            var intervalos = elementos
                .Select(x =>
                {
                    var intervalo = ObtenerIntervaloSemanal(
                        x.DiaSemana,
                        x.Inicio,
                        x.Fin,
                        x.CruzaDia);

                    return new
                    {
                        x.Descripcion,
                        intervalo.Inicio,
                        intervalo.Fin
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
                        $"Existe un empalme de {tipo} entre " +
                        $"'{anterior.Descripcion}' y " +
                        $"'{actual.Descripcion}'.");
                }
            }

            if (intervalos.Count > 0)
            {
                var primero = intervalos[0];
                var ultimo = intervalos[^1];

                if (ultimo.Fin >
                    primero.Inicio + MinutosSemana)
                {
                    throw new ArgumentException(
                        $"Existe un empalme de {tipo} " +
                        "entre domingo y lunes.");
                }
            }
        }

        #endregion


        #region VALIDAR COBERTURA OPERATIVA

        private static void ValidarCoberturaOperativa(
            List<ServicioHorarioRequest> horarios,
            List<ServicioTurnoRequest> turnos,
            List<string> advertencias)
        {
            var franjas = horarios
                .Select((horario, indice) =>
                {
                    var intervalo = ObtenerIntervaloSemanal(
                        horario.DiaSemana,
                        horario.HoraInicio,
                        horario.HoraFin,
                        horario.CruzaDia);

                    return new
                    {
                        Indice = indice,
                        Horario = horario,
                        intervalo.Inicio,
                        intervalo.Fin
                    };
                })
                .OrderBy(x => x.Inicio)
                .ToList();

            var turnosNormalizados = turnos
                .Select((turno, indice) =>
                {
                    var intervalo = ObtenerIntervaloSemanal(
                        turno.DiaSemana,
                        turno.HoraEntrada,
                        turno.HoraSalida,
                        turno.CruzaDia);

                    return new
                    {
                        Indice = indice,
                        Turno = turno,
                        intervalo.Inicio,
                        intervalo.Fin
                    };
                })
                .ToList();

            var asignaciones = new Dictionary<
                int,
                List<(
                    int IndiceTurno,
                    int Inicio,
                    int Fin)>>();

            foreach (var franja in franjas)
            {
                asignaciones[franja.Indice] =
                    new List<(int, int, int)>();
            }

            #region IDENTIFICAR FRANJA

            foreach (var turno in turnosNormalizados)
            {
                var coincidencias = new List<(
                    int IndiceFranja,
                    int Inicio,
                    int Fin)>();

                foreach (var franja in franjas)
                {
                    foreach (int desplazamiento in new[]
                    {
                -MinutosSemana,
                0,
                MinutosSemana
            })
                    {
                        int inicio =
                            turno.Inicio + desplazamiento;

                        int fin =
                            turno.Fin + desplazamiento;

                        if (inicio >= franja.Inicio &&
                            fin <= franja.Fin)
                        {
                            coincidencias.Add((
                                franja.Indice,
                                inicio,
                                fin));
                        }
                    }
                }

                if (coincidencias.Count != 1)
                {
                    throw new ArgumentException(
                        $"El turno '{turno.Turno.NombreTurno}' " +
                        $"del día {turno.Turno.DiaSemana} " +
                        "debe pertenecer completamente a una " +
                        "única franja operativa.");
                }

                var coincidencia = coincidencias[0];

                asignaciones[coincidencia.IndiceFranja].Add((
                    turno.Indice,
                    coincidencia.Inicio,
                    coincidencia.Fin));
            }

            #endregion

            #region VALIDAR CONTINUIDAD

            foreach (var franja in franjas)
            {
                var intervalos = asignaciones[franja.Indice]
                    .OrderBy(x => x.Inicio)
                    .ThenBy(x => x.Fin)
                    .ToList();

                string descripcion =
                    $"Día {franja.Horario.DiaSemana}: " +
                    $"{franja.Horario.HoraInicio:hh\\:mm} - " +
                    $"{franja.Horario.HoraFin:hh\\:mm}";

                if (intervalos.Count == 0)
                {
                    throw new ArgumentException(
                        $"La franja '{descripcion}' " +
                        "no tiene turnos configurados.");
                }

                int cursor = franja.Inicio;

                foreach (var intervalo in intervalos)
                {
                    var turno = turnos[intervalo.IndiceTurno];

                    if (intervalo.Inicio < cursor)
                    {
                        throw new ArgumentException(
                            $"El turno '{turno.NombreTurno}' " +
                            "se empalma con otro turno.");
                    }

                    if (intervalo.Inicio > cursor)
                    {
                        throw new ArgumentException(
                            $"Existe un hueco de configuración " +
                            $"en la franja '{descripcion}'.");
                    }

                    cursor = intervalo.Fin;
                }

                if (cursor != franja.Fin)
                {
                    throw new ArgumentException(
                        $"Los turnos no cubren completamente " +
                        $"la franja '{descripcion}'.");
                }

                int duracionMaxima = intervalos.Max(
                    x => x.Fin - x.Inicio);

                foreach (var intervalo in intervalos)
                {
                    int duracion =
                        intervalo.Fin - intervalo.Inicio;

                    if (duracion < duracionMaxima)
                    {
                        var turno = turnos[intervalo.IndiceTurno];

                        advertencias.Add(
                            $"El turno '{turno.NombreTurno}' " +
                            $"del día {turno.DiaSemana} tiene " +
                            $"{duracion} minutos frente a " +
                            $"{duracionMaxima} minutos del " +
                            "turno más largo de la franja.");
                    }
                }
            }

            #endregion
        }

        #endregion


        #region VALIDACIONES AUXILIARES

        private static void ValidarDiaSemana(
            byte diaSemana,
            string descripcion)
        {
            if (diaSemana < 1 || diaSemana > 7)
            {
                throw new ArgumentException(
                    $"{descripcion}: día de semana inválido.");
            }
        }


        private static void ValidarHora(
            TimeSpan entrada,
            TimeSpan salida,
            bool cruzaDia,
            bool es24Horas,
            string descripcion)
        {
            if (entrada < TimeSpan.Zero ||
                salida < TimeSpan.Zero ||
                entrada >= TimeSpan.FromDays(1) ||
                salida >= TimeSpan.FromDays(1))
            {
                throw new ArgumentException(
                    $"{descripcion}: hora fuera del rango permitido.");
            }

            if (entrada.Ticks % TimeSpan.TicksPerMinute != 0 ||
                salida.Ticks % TimeSpan.TicksPerMinute != 0)
            {
                throw new ArgumentException(
                    $"{descripcion}: las horas deben expresarse " +
                    "en minutos completos.");
            }

            if (es24Horas)
            {
                if (!cruzaDia || entrada != salida)
                {
                    throw new ArgumentException(
                        $"{descripcion}: una configuración de " +
                        "24 horas requiere horas iguales " +
                        "y CruzaDia = true.");
                }

                return;
            }

            if (entrada == salida)
            {
                throw new ArgumentException(
                    $"{descripcion}: las horas iguales " +
                    "requieren Es24Horas = true.");
            }

            if (!cruzaDia && salida < entrada)
            {
                throw new ArgumentException(
                    $"{descripcion}: la salida debe ser " +
                    "posterior a la entrada.");
            }

            if (cruzaDia && salida > entrada)
            {
                throw new ArgumentException(
                    $"{descripcion}: CruzaDia no coincide " +
                    "con el intervalo.");
            }

            int duracion = ObtenerDuracionMinutos(
                entrada,
                salida,
                cruzaDia);

            if (duracion <= 0 || duracion >= MinutosDia)
            {
                throw new ArgumentException(
                    $"{descripcion}: duración inválida.");
            }
        }


        private static int ObtenerDuracionMinutos(
            TimeSpan entrada,
            TimeSpan salida,
            bool cruzaDia)
        {
            return (int)(salida - entrada).TotalMinutes
                + (cruzaDia ? MinutosDia : 0);
        }


        private static (int Inicio, int Fin)
            ObtenerIntervaloSemanal(
                byte diaSemana,
                TimeSpan entrada,
                TimeSpan salida,
                bool cruzaDia)
        {
            int baseDia =
                (diaSemana - 1) * MinutosDia;

            int inicio =
                baseDia + (int)entrada.TotalMinutes;

            int fin =
                baseDia + (int)salida.TotalMinutes
                + (cruzaDia ? MinutosDia : 0);

            return (inicio, fin);
        }

        #endregion

        #endregion

    }
}