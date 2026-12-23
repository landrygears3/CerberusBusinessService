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
                var configuracion = ValidarConfiguracionPuestos(request);

                var puestos = configuracion.Puestos;

                var advertencias = configuracion.Advertencias;

                DateTime fechaVigencia = configuracion.FechaVigencia;

                bool esLegado = configuracion.EsLegado;

                bool esNuevo = request.ServicioId == 0;

                #region VALIDAR USUARIO Y REQUISITOS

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

                foreach (var puesto in puestos)
                {
                    ValidarRequisitosPuesto(puesto);
                }

                #endregion

                using var conn = new SqlConnection(_csCerberus);

                await conn.OpenAsync(ct);

                using var tx = conn.BeginTransaction(
                    System.Data.IsolationLevel.Serializable);

                CommandDefinition CrearComando(
                    string sql,
                    object? parametros = null)
                {
                    return new CommandDefinition(
                        sql,
                        parametros,
                        transaction: tx,
                        cancellationToken: ct);
                }

                try
                {
                    #region VALIDAR CATALOGOS

                    const string sqlTipo = @"
SELECT COUNT(1)
FROM dbo.CAT_TipoServicio
WHERE TipoServicioId = @Id
  AND Activo = 1;";

                    int tipoExiste = await conn.ExecuteScalarAsync<int>(
                        CrearComando(
                            sqlTipo,
                            new { Id = request.TipoServicioId }));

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
                        CrearComando(
                            sqlActividad,
                            new { Id = request.IdActividadServ }));

                    if (actividadExiste == 0)
                    {
                        throw new ArgumentException(
                            "La actividad del servicio no existe.");
                    }

                    #endregion


                    #region PARAMETROS DEL SERVICIO

                    int cantidadLegada =
                        CalcularCoberturaMaximaSemanal(puestos);

                    var parametrosServicio = new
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
                            CrearComando(sqlAlta, parametrosServicio));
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
                                CrearComando(
                                    sqlExiste,
                                    new { request.ServicioId }));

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

                        servicioId = request.ServicioId;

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

                        int actualizados = await conn.ExecuteAsync(
                            CrearComando(
                                sqlActualizar,
                                parametrosServicio));

                        if (actualizados != 1)
                        {
                            throw new InvalidOperationException(
                                "No fue posible actualizar el servicio.");
                        }
                    }

                    #endregion


                    #region VALIDAR PUESTOS EXISTENTES

                    const string sqlPuestosExistentes = @"
SELECT ServicioPuestoId

FROM dbo.Servicios_Puestos WITH (UPDLOCK, HOLDLOCK)

WHERE ServicioId = @ServicioId;";

                    var puestosExistentes =
                        (await conn.QueryAsync<int>(
                            CrearComando(
                                sqlPuestosExistentes,
                                new { ServicioId = servicioId })))
                        .ToHashSet();

                    const string sqlPuestosRequeridos = @"
SELECT DISTINCT P.ServicioPuestoId

FROM dbo.Servicios_Puestos P

INNER JOIN dbo.Servicios_Puestos_Vigencias V
    ON V.ServicioPuestoId = P.ServicioPuestoId

WHERE P.ServicioId = @ServicioId
  AND V.EsCancelada = 0
  AND V.Estatus = 1
  AND
  (
      V.FechaFinVigencia IS NULL
      OR V.FechaFinVigencia >= @FechaVigencia
  );";

                    var puestosRequeridos =
                        (await conn.QueryAsync<int>(
                            CrearComando(
                                sqlPuestosRequeridos,
                                new
                                {
                                    ServicioId = servicioId,
                                    FechaVigencia = fechaVigencia
                                })))
                        .ToHashSet();

                    #endregion


                    #region COMPATIBILIDAD CON MODELO LEGADO

                    if (esLegado && !esNuevo)
                    {
                        if (puestosRequeridos.Count != 1)
                        {
                            throw new InvalidOperationException(
                                "Debe enviar la configuración por puestos " +
                                "para modificar este servicio.");
                        }

                        int puestoId = puestosRequeridos.Single();

                        const string sqlPuestoLegado = @"
SELECT TOP (1)
    ServicioPuestoVigenciaId,
    ServicioPuestoId,
    NombrePuesto,
    Descripcion,
    Direccion,
    Latitud,
    Longitud,
    RadioEntradaMetros

FROM dbo.Servicios_Puestos_Vigencias

WHERE ServicioPuestoId = @ServicioPuestoId
  AND EsCancelada = 0
  AND Estatus = 1
  AND FechaInicioVigencia <= @FechaVigencia
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  )

ORDER BY
    FechaInicioVigencia DESC,
    ServicioPuestoVigenciaId DESC;";

                        var actual =
                            await conn.QuerySingleOrDefaultAsync<
                                ServicioPuestoVigenciaResponse>(
                                CrearComando(
                                    sqlPuestoLegado,
                                    new
                                    {
                                        ServicioPuestoId = puestoId,
                                        FechaVigencia = fechaVigencia
                                    }));

                        if (actual == null)
                        {
                            throw new InvalidOperationException(
                                "No existe una configuración vigente del puesto.");
                        }

                        var puestoLegado = puestos.Single();

                        puestoLegado.ServicioPuestoId = puestoId;
                        puestoLegado.NombrePuesto = actual.NombrePuesto;
                        puestoLegado.Descripcion = actual.Descripcion;
                        puestoLegado.Direccion = actual.Direccion;

                        puestoLegado.Latitud =
                            actual.Latitud ?? request.Latitud;

                        puestoLegado.Longitud =
                            actual.Longitud ?? request.Longitud;

                        puestoLegado.RadioEntradaMetros =
                            actual.RadioEntradaMetros
                            ?? request.RadioEntradaMetros;
                    }

                    #endregion


                    #region VALIDAR INTEGRIDAD

                    var puestosRecibidos = puestos
                        .Where(x => x.ServicioPuestoId > 0)
                        .Select(x => x.ServicioPuestoId)
                        .ToHashSet();

                    if (puestosRecibidos.Any(
                        x => !puestosExistentes.Contains(x)))
                    {
                        throw new ArgumentException(
                            "Uno o más puestos no pertenecen al servicio.");
                    }

                    if (puestosRequeridos.Any(
                        x => !puestosRecibidos.Contains(x)))
                    {
                        throw new InvalidOperationException(
                            "Debe incluir todos los puestos activos o programados. " +
                            "No se permite omitir puestos para darlos de baja.");
                    }

                    const string sqlConfiguracionLegada = @"
SELECT
(
    SELECT COUNT_BIG(*)

    FROM dbo.Servicios_Horarios

    WHERE ServicioId = @ServicioId
      AND ServicioPuestoId IS NULL
)
+
(
    SELECT COUNT_BIG(*)

    FROM dbo.Servicios_Turnos

    WHERE ServicioId = @ServicioId
      AND ServicioPuestoId IS NULL
);";

                    long registrosSinPuesto =
                        await conn.ExecuteScalarAsync<long>(
                            CrearComando(
                                sqlConfiguracionLegada,
                                new { ServicioId = servicioId }));

                    if (registrosSinPuesto > 0)
                    {
                        throw new InvalidOperationException(
                            "Existen configuraciones históricas o actuales " +
                            "sin un puesto asociado.");
                    }

                    foreach (var puesto in puestos)
                    {
                        ValidarGeolocalizacionPuesto(puesto);
                    }

                    #endregion


                    #region SCRIPTS DE PUESTOS

                    const string sqlAltaPuesto = @"
INSERT INTO dbo.Servicios_Puestos
(
    ServicioId,
    NombrePuesto,
    Descripcion,
    Direccion,
    Latitud,
    Longitud,
    RadioEntradaMetros,
    Estatus,
    UsuarioAlta
)
OUTPUT INSERTED.ServicioPuestoId
VALUES
(
    @ServicioId,
    @NombrePuesto,
    @Descripcion,
    @Direccion,
    @Latitud,
    @Longitud,
    @RadioEntradaMetros,
    1,
    @UsuarioOperacion
);";

                    const string sqlAuditarPuesto = @"
UPDATE dbo.Servicios_Puestos

SET
    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion

WHERE ServicioId = @ServicioId
  AND ServicioPuestoId = @ServicioPuestoId;";

                    const string sqlVigenciaAnterior = @"
SELECT TOP (1)
    ServicioPuestoVigenciaId

FROM dbo.Servicios_Puestos_Vigencias

WHERE ServicioPuestoId = @ServicioPuestoId
  AND EsCancelada = 0
  AND FechaInicioVigencia <= @FechaVigencia
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  )

ORDER BY
    FechaInicioVigencia DESC,
    ServicioPuestoVigenciaId DESC;";

                    const string sqlCerrarVigencias = @"

UPDATE dbo.Servicios_Puestos_Vigencias

SET
    FechaFinVigencia = DATEADD(DAY, -1, @FechaVigencia),
    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion

WHERE ServicioPuestoId = @ServicioPuestoId
  AND EsCancelada = 0
  AND FechaInicioVigencia < @FechaVigencia
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  );


UPDATE dbo.Servicios_Puestos_Vigencias

SET
    EsCancelada = 1,
    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion

WHERE ServicioPuestoId = @ServicioPuestoId
  AND EsCancelada = 0
  AND FechaInicioVigencia >= @FechaVigencia;";

                    const string sqlInsertarVigencia = @"
INSERT INTO dbo.Servicios_Puestos_Vigencias
(
    ServicioPuestoId,
    NombrePuesto,
    Descripcion,
    Direccion,
    Latitud,
    Longitud,
    RadioEntradaMetros,
    FechaInicioVigencia,
    FechaFinVigencia,
    Estatus,
    EsCancelada,
    EsMigracion,
    RequisitosConfigurados,
    UsuarioAlta
)
OUTPUT INSERTED.ServicioPuestoVigenciaId
VALUES
(
    @ServicioPuestoId,
    @NombrePuesto,
    @Descripcion,
    @Direccion,
    @Latitud,
    @Longitud,
    @RadioEntradaMetros,
    @FechaVigencia,
    NULL,
    1,
    0,
    0,
    0,
    @UsuarioOperacion
);";

                    #endregion


                    #region SCRIPTS DE HORARIOS Y TURNOS

                    const string sqlCerrarConfiguraciones = @"

UPDATE dbo.Servicios_Horarios

SET FechaFinVigencia =
    DATEADD(DAY, -1, @FechaVigencia)

WHERE ServicioId = @ServicioId
  AND ServicioPuestoId = @ServicioPuestoId
  AND Estatus = 1
  AND FechaInicioVigencia < @FechaVigencia
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  );


UPDATE dbo.Servicios_Turnos

SET
    FechaFinVigencia = DATEADD(DAY, -1, @FechaVigencia),
    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion

WHERE ServicioId = @ServicioId
  AND ServicioPuestoId = @ServicioPuestoId
  AND Estatus = 1
  AND FechaInicioVigencia < @FechaVigencia
  AND
  (
      FechaFinVigencia IS NULL
      OR FechaFinVigencia >= @FechaVigencia
  );


UPDATE dbo.Servicios_Horarios

SET Estatus = 0

WHERE ServicioId = @ServicioId
  AND ServicioPuestoId = @ServicioPuestoId
  AND Estatus = 1
  AND FechaInicioVigencia >= @FechaVigencia;


UPDATE dbo.Servicios_Turnos

SET
    Estatus = 0,
    FechaModificacion = SYSDATETIME(),
    UsuarioModificacion = @UsuarioOperacion

WHERE ServicioId = @ServicioId
  AND ServicioPuestoId = @ServicioPuestoId
  AND Estatus = 1
  AND FechaInicioVigencia >= @FechaVigencia;";

                    const string sqlInsertarHorario = @"
INSERT INTO dbo.Servicios_Horarios
(
    ServicioId,
    ServicioPuestoId,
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
    @ServicioPuestoId,
    @DiaSemana,
    @HoraInicio,
    @HoraFin,
    @CruzaDia,
    @Es24Horas,
    @FechaVigencia,
    NULL,
    1
);";

                    const string sqlInsertarTurno = @"
INSERT INTO dbo.Servicios_Turnos
(
    ServicioId,
    ServicioPuestoId,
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
    @ServicioPuestoId,
    @NombreTurno,
    @DiaSemana,
    @HoraEntrada,
    @HoraSalida,
    @CruzaDia,
    @Es24Horas,
    @DescansoMinutos,
    @CantidadGuardias,
    @FechaVigencia,
    NULL,
    1,
    @UsuarioOperacion
);";

                    #endregion


                    #region PERSISTIR CONFIGURACION POR PUESTO

                    foreach (var puesto in puestos)
                    {
                        int servicioPuestoId = puesto.ServicioPuestoId;

                        long? vigenciaAnteriorId = null;

                        if (servicioPuestoId == 0)
                        {
                            servicioPuestoId =
                                await conn.ExecuteScalarAsync<int>(
                                    CrearComando(
                                        sqlAltaPuesto,
                                        new
                                        {
                                            ServicioId = servicioId,

                                            NombrePuesto =
                                                puesto.NombrePuesto.Trim(),

                                            Descripcion =
                                                puesto.Descripcion?.Trim(),

                                            Direccion =
                                                puesto.Direccion?.Trim(),

                                            puesto.Latitud,
                                            puesto.Longitud,
                                            puesto.RadioEntradaMetros,

                                            UsuarioOperacion =
                                                usuarioOperacion
                                        }));
                        }
                        else
                        {
                            // Recuperar la configuración anterior antes
                            // de cerrar o cancelar sus vigencias.

                            vigenciaAnteriorId =
                                await conn.QuerySingleOrDefaultAsync<long?>(
                                    CrearComando(
                                        sqlVigenciaAnterior,
                                        new
                                        {
                                            ServicioPuestoId =
                                                servicioPuestoId,

                                            FechaVigencia =
                                                fechaVigencia
                                        }));

                            await conn.ExecuteAsync(
                                CrearComando(
                                    sqlAuditarPuesto,
                                    new
                                    {
                                        ServicioId = servicioId,
                                        ServicioPuestoId = servicioPuestoId,
                                        UsuarioOperacion = usuarioOperacion
                                    }));
                        }

                        var parametrosPuesto = new
                        {
                            ServicioId = servicioId,

                            ServicioPuestoId = servicioPuestoId,

                            NombrePuesto =
                                puesto.NombrePuesto.Trim(),

                            Descripcion =
                                puesto.Descripcion?.Trim(),

                            Direccion =
                                puesto.Direccion?.Trim(),

                            puesto.Latitud,
                            puesto.Longitud,
                            puesto.RadioEntradaMetros,

                            FechaVigencia = fechaVigencia,

                            UsuarioOperacion = usuarioOperacion
                        };

                        #region CERRAR CONFIGURACIONES ANTERIORES

                        await conn.ExecuteAsync(
                            CrearComando(
                                sqlCerrarVigencias,
                                parametrosPuesto));

                        await conn.ExecuteAsync(
                            CrearComando(
                                sqlCerrarConfiguraciones,
                                parametrosPuesto));

                        #endregion


                        #region INSERTAR VIGENCIA DEL PUESTO

                        long servicioPuestoVigenciaId =
                            await conn.ExecuteScalarAsync<long>(
                                CrearComando(
                                    sqlInsertarVigencia,
                                    parametrosPuesto));

                        #endregion


                        #region PERSISTIR REQUISITOS

                        try
                        {
                            await PersistirRequisitosPuestoAsync(
                                conn,
                                tx,
                                servicioPuestoVigenciaId,
                                vigenciaAnteriorId,
                                puesto.Requisitos,
                                ct);
                        }
                        catch (ArgumentException ex)
                        {
                            throw new ArgumentException(
                                $"Puesto '{puesto.NombrePuesto}': {ex.Message}",
                                ex);
                        }

                        #endregion


                        #region INSERTAR HORARIOS

                        foreach (var horario in puesto.Horarios
                            .OrderBy(x => x.DiaSemana)
                            .ThenBy(x => x.HoraInicio))
                        {
                            await conn.ExecuteAsync(
                                CrearComando(
                                    sqlInsertarHorario,
                                    new
                                    {
                                        ServicioId = servicioId,
                                        ServicioPuestoId = servicioPuestoId,

                                        horario.DiaSemana,
                                        horario.HoraInicio,
                                        horario.HoraFin,
                                        horario.CruzaDia,
                                        horario.Es24Horas,

                                        FechaVigencia = fechaVigencia
                                    }));
                        }

                        #endregion


                        #region INSERTAR TURNOS

                        foreach (var turno in puesto.Turnos
                            .OrderBy(x => x.DiaSemana)
                            .ThenBy(x => x.HoraEntrada))
                        {
                            await conn.ExecuteAsync(
                                CrearComando(
                                    sqlInsertarTurno,
                                    new
                                    {
                                        ServicioId = servicioId,
                                        ServicioPuestoId = servicioPuestoId,

                                        NombreTurno =
                                            turno.NombreTurno.Trim(),

                                        turno.DiaSemana,
                                        turno.HoraEntrada,
                                        turno.HoraSalida,
                                        turno.CruzaDia,
                                        turno.Es24Horas,
                                        turno.DescansoMinutos,
                                        turno.CantidadGuardias,

                                        FechaVigencia = fechaVigencia,

                                        UsuarioOperacion = usuarioOperacion
                                    }));
                        }

                        #endregion
                    }

                    #endregion


                    #region DETECTAR TRANSICIONES NOCTURNAS

                    if (!esNuevo)
                    {
                        const string sqlTransiciones = @"
;WITH IntervalosProtegidos AS
(
    SELECT
        E.Tipo COLLATE DATABASE_DEFAULT AS Tipo,
        E.ServicioPuestoId,
        E.RegistroId,
        E.Nombre COLLATE DATABASE_DEFAULT AS Nombre,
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

        H.ServicioPuestoId,

        CAST(H.ServicioHorarioId AS BIGINT) AS RegistroId,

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

        T.ServicioPuestoId,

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

        DATEADD
        (
            DAY,
            DATEDIFF(
                DAY,
                CONVERT(DATE, '19000101', 112),
                @FechaVigencia
            ),
            CAST(N.HoraEntrada AS DATETIME2(7))
        ) AS InicioOriginal,

        DATEADD
        (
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
        N.ServicioPuestoId,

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
        AND P.ServicioPuestoId = N.ServicioPuestoId
        AND P.InicioEfectivo < N.FinOriginal
        AND P.FinEfectivo > N.InicioOriginal
)
SELECT
    CASE

        WHEN Tipo = 'TURNO'

        THEN CONCAT
        (
            N'Puesto ID ',
            ServicioPuestoId,

            N': transición nocturna. El turno anterior ',

            N'''',
            NombreAnterior COLLATE DATABASE_DEFAULT,

            N''' (ID ',
            RegistroAnteriorId,

            N') conserva prioridad sobre el turno nuevo ',

            N'''',
            NombreNuevo COLLATE DATABASE_DEFAULT,

            N''' (ID ',
            RegistroNuevoId,

            N') desde ',

            CONVERT(VARCHAR(19), InicioConflicto, 120)
                COLLATE DATABASE_DEFAULT,

            N' hasta ',

            CONVERT(VARCHAR(19), FinConflicto, 120)
                COLLATE DATABASE_DEFAULT,

            N'. Se conservan ',
            CantidadGuardias,

            N' guardias requeridos durante este intervalo.'
        )

        ELSE CONCAT
        (
            N'Puesto ID ',
            ServicioPuestoId,

            N': transición nocturna. El horario anterior ID ',

            RegistroAnteriorId,

            N' conserva prioridad sobre el horario nuevo ID ',

            RegistroNuevoId,

            N' desde ',

            CONVERT(VARCHAR(19), InicioConflicto, 120)
                COLLATE DATABASE_DEFAULT,

            N' hasta ',

            CONVERT(VARCHAR(19), FinConflicto, 120)
                COLLATE DATABASE_DEFAULT,

            N'.'
        )

    END AS Advertencia

FROM Conflictos

WHERE FinConflicto > InicioConflicto

ORDER BY
    ServicioPuestoId,
    CASE WHEN Tipo = 'HORARIO' THEN 0 ELSE 1 END,
    InicioConflicto,
    RegistroAnteriorId,
    RegistroNuevoId;";

                        int diaSemana =
                            ((int)fechaVigencia.DayOfWeek + 6) % 7 + 1;

                        var advertenciasTransicion =
                            await conn.QueryAsync<string>(
                                CrearComando(
                                    sqlTransiciones,
                                    new
                                    {
                                        ServicioId = servicioId,
                                        FechaVigencia = fechaVigencia,
                                        DiaSemana = diaSemana
                                    }));

                        advertencias.AddRange(advertenciasTransicion);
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
            catch (OverflowException)
            {
                response.isSuccess = false;
                response.code = 400;
                response.message =
                    "La cantidad de guardias excede el rango permitido.";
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
        S.Direccion

    FROM dbo.Servicio S
),
CoberturaBase AS
(
    SELECT
        S.ServicioId,
        C.TieneConfiguracion,
        C.CantidadEmpleadosRequeridos

    FROM ServiciosBase S

    CROSS APPLY dbo.FN_Servicio_CoberturaSemanal
    (
        S.ServicioId,
        @FechaActual
    ) C
),
IntervalosEfectivos AS
(
    SELECT
        E.ServicioId,
        E.ServicioPuestoId,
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
        E.InicioDiferido

    FROM ServiciosBase S

    CROSS APPLY dbo.FN_Servicio_IntervalosConCobertura
    (
        S.ServicioId,
        @FechaActual
    ) E
),
IntervalosRequeridos AS
(
    SELECT
        ROW_NUMBER() OVER
        (
            ORDER BY
                C.ServicioId,
                C.InicioEfectivo,
                C.FinEfectivo

        ) AS IntervaloId,

        C.ServicioId,
        C.InicioEfectivo,
        C.FinEfectivo,
        C.CantidadGuardias

    FROM ServiciosBase S

    CROSS APPLY dbo.FN_Servicio_CoberturaDia
    (
        S.ServicioId,
        @FechaActual
    ) C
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

        CAST(1 AS BIT) AS TieneOperacionDia,

        CAST
        (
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

            ) AS BIT

        ) AS TieneTransicionNocturna

    FROM IntervalosEfectivos

    GROUP BY ServicioId
),

-- ============================================
-- ASIGNACIONES DE PERSONAL
-- EVALUACION PROVISIONAL POR SERVICIO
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

    SELECT CAST(@FechaActual AS DATE)
),
AsignacionesBase AS
(
    SELECT
        SE.ServicioId,

        1 AS TipoAsignacion,

        ISNULL(
            SE.EmpleadoCubiertoId,
            SE.EmpleadoId
        ) AS EmpleadoCoberturaId,

        F.FechaOperativa,

        SE.HoraEntrada,
        SE.HoraSalida,
        SE.SalidaDiaSiguiente

    FROM dbo.ServicioEmpleado SE

    CROSS JOIN FechasAsignacion F

    WHERE CAST(SE.FechaInicio AS DATE) <= F.FechaOperativa

      AND
      (
          SE.FechaFin IS NULL
          OR CAST(SE.FechaFin AS DATE) >= F.FechaOperativa
      )

    UNION ALL

    SELECT
        SS.ServicioId,
        2,
        SS.SupervisorEmpleadoId,
        F.FechaOperativa,
        SS.HoraEntrada,
        SS.HoraSalida,
        SS.SalidaDiaSiguiente

    FROM dbo.ServicioSupervisor SS

    CROSS JOIN FechasAsignacion F

    WHERE CAST(SS.FechaInicio AS DATE) <= F.FechaOperativa

      AND
      (
          SS.FechaFin IS NULL
          OR CAST(SS.FechaFin AS DATE) >= F.FechaOperativa
      )
),
AsignacionIntervalos AS
(
    SELECT
        A.ServicioId,
        A.TipoAsignacion,
        A.EmpleadoCoberturaId,

        DATEADD
        (
            DAY,
            DATEDIFF
            (
                DAY,
                CONVERT(DATE, '19000101', 112),
                A.FechaOperativa
            ),
            CAST(A.HoraEntrada AS DATETIME2(7))

        ) AS InicioIntervalo,

        DATEADD
        (
            DAY,
            DATEDIFF
            (
                DAY,
                CONVERT(DATE, '19000101', 112),
                A.FechaOperativa
            )
            + CASE
                WHEN A.SalidaDiaSiguiente = 1 THEN 1
                ELSE 0
              END,

            CAST(A.HoraSalida AS DATETIME2(7))

        ) AS FinIntervalo

    FROM AsignacionesBase A
),

-- ============================================
-- SEGMENTACION DE COBERTURA Y ASIGNACIONES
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
        A.InicioIntervalo

    FROM IntervalosRequeridos I

    INNER JOIN AsignacionIntervalos A
        ON A.ServicioId = I.ServicioId
        AND A.InicioIntervalo > I.InicioEfectivo
        AND A.InicioIntervalo < I.FinEfectivo

    WHERE A.FinIntervalo > A.InicioIntervalo

    UNION

    SELECT
        I.IntervaloId,
        I.ServicioId,
        I.CantidadGuardias,
        A.FinIntervalo

    FROM IntervalosRequeridos I

    INNER JOIN AsignacionIntervalos A
        ON A.ServicioId = I.ServicioId
        AND A.FinIntervalo > I.InicioEfectivo
        AND A.FinIntervalo < I.FinEfectivo

    WHERE A.FinIntervalo > A.InicioIntervalo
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

            WHEN MAX
            (
                CASE
                    WHEN A.TipoAsignacion = 2 THEN 1
                    ELSE 0
                END
            ) = 1

            THEN 0

            ELSE 1

        END AS FaltaSupervisor,

        COUNT
        (
            DISTINCT

            CASE
                WHEN A.TipoAsignacion = 1
                    THEN A.EmpleadoCoberturaId

                ELSE NULL
            END

        ) AS CantidadCobertura

    FROM Segmentos SEG

    LEFT JOIN AsignacionIntervalos A
        ON A.ServicioId = SEG.ServicioId
        AND A.InicioIntervalo <= SEG.InicioSegmento
        AND A.FinIntervalo >= SEG.FinSegmento

    WHERE SEG.FinSegmento IS NOT NULL
      AND SEG.FinSegmento > SEG.InicioSegmento

    GROUP BY
        SEG.IntervaloId,
        SEG.ServicioId,
        SEG.CantidadGuardias,
        SEG.InicioSegmento,
        SEG.FinSegmento
),
Incidencias AS
(
    SELECT
        S.ServicioId,

        ISNULL(
            MAX(E.FaltaSupervisor),
            0
        ) AS FaltaSupervisor,

        ISNULL
        (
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

        ISNULL
        (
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

            WHEN ISNULL(CB.TieneConfiguracion, 0) = 0
             AND OD.ServicioId IS NULL
                THEN 7

            WHEN OD.ServicioId IS NULL
                THEN 8

            WHEN I.FaltaSupervisor
               + I.FaltaCobertura
               + I.ExcesoCobertura > 1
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
            var response = new ResponseModel<ServicioResponse>();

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

SET NOCOUNT ON;

-- ============================================
-- VIGENCIAS INCLUIDAS EN LA CONSULTA
-- ============================================

DECLARE @VigenciasConsulta TABLE
(
    ServicioPuestoVigenciaId BIGINT NOT NULL PRIMARY KEY
);

INSERT INTO @VigenciasConsulta
(
    ServicioPuestoVigenciaId
)
SELECT
    V.ServicioPuestoVigenciaId

FROM dbo.Servicios_Puestos_Vigencias V

INNER JOIN dbo.Servicios_Puestos P
    ON P.ServicioPuestoId = V.ServicioPuestoId

WHERE P.ServicioId = @ServicioId
  AND
  (
      @IncluirHistorial = 1

      OR

      (
          V.EsCancelada = 0
          AND V.FechaInicioVigencia <= @FechaActual
          AND
          (
              V.FechaFinVigencia IS NULL
              OR V.FechaFinVigencia >= @FechaActual
          )
      )
  );


-- ============================================
-- 1. DATOS GENERALES DEL SERVICIO
-- ============================================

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

    ISNULL(CS.CantidadEmpleadosRequeridos, 0)
        AS CantidadEmpleadosRequeridos,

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

OUTER APPLY dbo.FN_Servicio_CoberturaSemanal
(
    S.ServicioId,
    @FechaActual
) CS

WHERE S.ServicioId = @ServicioId;


-- ============================================
-- 2. PUESTOS CON CONFIGURACION VIGENTE
-- ============================================

SELECT
    P.ServicioPuestoId,
    P.ServicioId,

    V.ServicioPuestoVigenciaId,

    CAST
    (
        CASE
            WHEN V.ServicioPuestoVigenciaId IS NULL THEN 0
            ELSE 1
        END AS BIT
    ) AS TieneVigencia,

    ISNULL(V.NombrePuesto, '') AS NombrePuesto,

    V.Descripcion,
    V.Direccion,
    V.Latitud,
    V.Longitud,
    V.RadioEntradaMetros,

    ISNULL(V.Estatus, 0) AS Estatus,

    V.EsMigracion,
    V.FechaInicioVigencia,
    V.FechaFinVigencia,

    P.FechaAlta,
    P.UsuarioAlta,
    P.FechaModificacion,
    P.UsuarioModificacion,

    V.RequisitosConfigurados

FROM dbo.Servicios_Puestos P

OUTER APPLY
(
    SELECT TOP (1)
        PV.ServicioPuestoVigenciaId,
        PV.NombrePuesto,
        PV.Descripcion,
        PV.Direccion,
        PV.Latitud,
        PV.Longitud,
        PV.RadioEntradaMetros,
        PV.Estatus,
        PV.EsMigracion,
        PV.FechaInicioVigencia,
        PV.FechaFinVigencia,
        PV.RequisitosConfigurados

    FROM dbo.Servicios_Puestos_Vigencias PV

    WHERE PV.ServicioPuestoId = P.ServicioPuestoId
      AND PV.EsCancelada = 0
      AND PV.FechaInicioVigencia <= @FechaActual
      AND
      (
          PV.FechaFinVigencia IS NULL
          OR PV.FechaFinVigencia >= @FechaActual
      )

    ORDER BY
        PV.FechaInicioVigencia DESC,
        PV.ServicioPuestoVigenciaId DESC

) V

WHERE P.ServicioId = @ServicioId
  AND
  (
      @IncluirHistorial = 1
      OR V.ServicioPuestoVigenciaId IS NOT NULL
  )

ORDER BY
    TieneVigencia DESC,
    Estatus DESC,
    NombrePuesto,
    P.ServicioPuestoId;


-- ============================================
-- 3. HISTORIAL DE VIGENCIAS DE PUESTOS
-- ============================================

SELECT
    V.ServicioPuestoVigenciaId,
    V.ServicioPuestoId,
    V.NombrePuesto,
    V.Descripcion,
    V.Direccion,
    V.Latitud,
    V.Longitud,
    V.RadioEntradaMetros,
    V.FechaInicioVigencia,
    V.FechaFinVigencia,
    V.Estatus,
    V.EsCancelada,
    V.EsMigracion,
    V.FechaAlta,
    V.UsuarioAlta,
    V.FechaModificacion,
    V.UsuarioModificacion,
    V.RequisitosConfigurados

FROM dbo.Servicios_Puestos_Vigencias V

INNER JOIN @VigenciasConsulta VC
    ON VC.ServicioPuestoVigenciaId =
       V.ServicioPuestoVigenciaId

ORDER BY
    V.ServicioPuestoId,
    V.FechaInicioVigencia DESC,
    V.ServicioPuestoVigenciaId DESC;


-- ============================================
-- 4. HORARIOS OPERATIVOS CONFIGURADOS
-- ============================================

SELECT
    ServicioHorarioId,
    ServicioId,
    ServicioPuestoId,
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
-- 5. TURNOS CONFIGURADOS
-- ============================================

SELECT
    ServicioTurnoId,
    ServicioId,
    ServicioPuestoId,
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
-- 6. INTERVALOS EFECTIVOS POR PUESTO
-- ============================================

SELECT
    E.Tipo,
    E.ServicioId,
    E.ServicioPuestoId,
    E.RegistroId,
    E.Nombre,
    E.FechaOperativa,
    E.CruzaDia,
    E.Es24Horas,
    E.CantidadGuardias,
    E.FechaInicioVigencia,
    E.FechaFinVigencia,
    E.InicioOriginal,
    E.FinOriginal,
    E.InicioEfectivo,
    E.FinEfectivo,
    E.DuracionEfectivaMinutos,
    E.ProvieneDiaAnterior,
    E.InicioDiferido

FROM dbo.FN_Servicio_IntervalosConCobertura
(
    @ServicioId,
    @FechaActual
) E

ORDER BY
    E.InicioEfectivo,
    E.ServicioPuestoId,
    E.Tipo,
    E.RegistroId;


-- ============================================
-- 7. COBERTURA CONSOLIDADA DEL SERVICIO
-- ============================================

SELECT
    C.ServicioId,
    C.FechaConsulta,
    C.InicioEfectivo,
    C.FinEfectivo,
    C.CantidadGuardias,
    C.DuracionMinutos

FROM dbo.FN_Servicio_CoberturaDia
(
    @ServicioId,
    @FechaActual
) C

ORDER BY C.InicioEfectivo;


-- ============================================
-- 8. REQUISITOS DE EQUIPO
-- ============================================

SELECT
    E.ServicioPuestoRequisitoEquipoId,
    E.ServicioPuestoVigenciaId,
    E.IdObjeto,
    E.DescripcionEquipo,
    E.Cantidad,
    E.RequiereNumeroSerie,
    E.NumeroSerie

FROM dbo.Servicios_Puestos_RequisitosEquipo E

INNER JOIN @VigenciasConsulta VC
    ON VC.ServicioPuestoVigenciaId =
       E.ServicioPuestoVigenciaId

ORDER BY
    E.ServicioPuestoVigenciaId,
    E.IdObjeto,
    E.ServicioPuestoRequisitoEquipoId;


-- ============================================
-- 9. REQUISITOS DE PERFIL
-- ============================================

SELECT
    P.ServicioPuestoVigenciaId,
    P.EscolaridadId,
    P.DescripcionPerfil

FROM dbo.Servicios_Puestos_RequisitosPerfil P

INNER JOIN @VigenciasConsulta VC
    ON VC.ServicioPuestoVigenciaId =
       P.ServicioPuestoVigenciaId

ORDER BY
    P.ServicioPuestoVigenciaId;


-- ============================================
-- 10. REQUISITOS DOCUMENTALES
-- ============================================

SELECT
    D.ServicioPuestoVigenciaId,
    D.IdDocumento,
    D.RequiereVigencia,
    D.RequiereExpedicion,
    D.DescripcionRequisito

FROM dbo.Servicios_Puestos_RequisitosDocumentos D

INNER JOIN @VigenciasConsulta VC
    ON VC.ServicioPuestoVigenciaId =
       D.ServicioPuestoVigenciaId

ORDER BY
    D.ServicioPuestoVigenciaId,
    D.IdDocumento;


-- ============================================
-- 11. CONSIGNAS DEL PUESTO
-- ============================================

SELECT
    C.ServicioPuestoConsignaId,
    C.ServicioPuestoVigenciaId,
    C.Orden,
    C.Descripcion,
    C.EsObligatoria,
    C.RequiereEnterado

FROM dbo.Servicios_Puestos_Consignas C

INNER JOIN @VigenciasConsulta VC
    ON VC.ServicioPuestoVigenciaId =
       C.ServicioPuestoVigenciaId

ORDER BY
    C.ServicioPuestoVigenciaId,
    C.Orden;";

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
                    #region DATOS GENERALES

                    servicio = await result
                        .ReadSingleOrDefaultAsync<ServicioResponse>();

                    #endregion


                    #region PUESTOS

                    var puestos =
                        (await result
                            .ReadAsync<ServicioPuestoResponse>())
                        .ToList();

                    #endregion


                    #region VIGENCIAS DE PUESTOS

                    var vigencias =
                        (await result
                            .ReadAsync<ServicioPuestoVigenciaResponse>())
                        .ToList();

                    #endregion


                    #region HORARIOS

                    var horarios =
                        (await result
                            .ReadAsync<ServicioHorarioResponse>())
                        .ToList();

                    #endregion


                    #region TURNOS

                    var turnos =
                        (await result
                            .ReadAsync<ServicioTurnoResponse>())
                        .ToList();

                    #endregion


                    #region INTERVALOS EFECTIVOS

                    var intervalosEfectivos =
                        (await result
                            .ReadAsync<ServicioIntervaloEfectivoResponse>())
                        .ToList();

                    #endregion


                    #region COBERTURA CONSOLIDADA

                    var coberturaConsolidada =
                        (await result
                            .ReadAsync<ServicioCoberturaIntervaloResponse>())
                        .ToList();

                    #endregion


                    #region REQUISITOS DE PUESTOS

                    var equipos =
                        (await result
                            .ReadAsync<ServicioPuestoEquipoResponse>())
                        .ToList();

                    var perfiles =
                        (await result
                            .ReadAsync<ServicioPuestoPerfilResponse>())
                        .ToList();

                    var documentos =
                        (await result
                            .ReadAsync<ServicioPuestoDocumentoResponse>())
                        .ToList();

                    var consignas =
                        (await result
                            .ReadAsync<ServicioPuestoConsignaResponse>())
                        .ToList();

                    #endregion


                    if (servicio != null)
                    {
                        #region AGRUPAR REQUISITOS POR VIGENCIA

                        var equiposPorVigencia = equipos
                            .ToLookup(x =>
                                x.ServicioPuestoVigenciaId);

                        var perfilesPorVigencia = perfiles
                            .ToDictionary(x =>
                                x.ServicioPuestoVigenciaId);

                        var documentosPorVigencia = documentos
                            .ToLookup(x =>
                                x.ServicioPuestoVigenciaId);

                        var consignasPorVigencia = consignas
                            .ToLookup(x =>
                                x.ServicioPuestoVigenciaId);

                        foreach (var vigencia in vigencias)
                        {
                            if (!vigencia.RequisitosConfigurados)
                            {
                                vigencia.Requisitos = null;

                                continue;
                            }

                            long vigenciaId =
                                vigencia.ServicioPuestoVigenciaId;

                            perfilesPorVigencia.TryGetValue(
                                vigenciaId,
                                out var perfil);

                            vigencia.Requisitos =
                                new ServicioPuestoRequisitosResponse
                                {
                                    Equipo =
                                        equiposPorVigencia[vigenciaId]
                                            .ToList(),

                                    Perfil = perfil,

                                    Documentos =
                                        documentosPorVigencia[vigenciaId]
                                            .ToList(),

                                    Consignas =
                                        consignasPorVigencia[vigenciaId]
                                            .OrderBy(x => x.Orden)
                                            .ToList()
                                };
                        }

                        #endregion


                        #region AGRUPAR CONFIGURACION POR PUESTO

                        var vigenciasPorPuesto = vigencias
                            .ToLookup(x => x.ServicioPuestoId);

                        var horariosPorPuesto = horarios
                            .Where(x => x.ServicioPuestoId.HasValue)
                            .ToLookup(x => x.ServicioPuestoId!.Value);

                        var turnosPorPuesto = turnos
                            .Where(x => x.ServicioPuestoId.HasValue)
                            .ToLookup(x => x.ServicioPuestoId!.Value);

                        var horariosEfectivosPorPuesto =
                            intervalosEfectivos
                                .Where(x =>
                                    x.Tipo == "HORARIO" &&
                                    x.ServicioPuestoId.HasValue)
                                .ToLookup(x =>
                                    x.ServicioPuestoId!.Value);

                        var turnosEfectivosPorPuesto =
                            intervalosEfectivos
                                .Where(x =>
                                    x.Tipo == "TURNO" &&
                                    x.ServicioPuestoId.HasValue)
                                .ToLookup(x =>
                                    x.ServicioPuestoId!.Value);

                        foreach (var puesto in puestos)
                        {
                            puesto.Vigencias =
                                vigenciasPorPuesto[
                                    puesto.ServicioPuestoId
                                ].ToList();

                            puesto.Horarios =
                                horariosPorPuesto[
                                    puesto.ServicioPuestoId
                                ].ToList();

                            puesto.Turnos =
                                turnosPorPuesto[
                                    puesto.ServicioPuestoId
                                ].ToList();

                            puesto.HorariosEfectivos =
                                horariosEfectivosPorPuesto[
                                    puesto.ServicioPuestoId
                                ].ToList();

                            puesto.TurnosEfectivos =
                                turnosEfectivosPorPuesto[
                                    puesto.ServicioPuestoId
                                ].ToList();


                            #region REQUISITOS DE LA VIGENCIA CONSULTADA

                            var vigenciaConsultada =
                                puesto.ServicioPuestoVigenciaId.HasValue

                                ? puesto.Vigencias.FirstOrDefault(x =>
                                    x.ServicioPuestoVigenciaId ==
                                    puesto.ServicioPuestoVigenciaId.Value)

                                : null;

                            puesto.RequisitosConfigurados =
                                vigenciaConsultada?.RequisitosConfigurados;

                            puesto.Requisitos =
                                vigenciaConsultada?.Requisitos;

                            #endregion
                        }

                        servicio.Puestos = puestos;

                        #endregion


                        #region CONFIGURACION GENERAL DEL SERVICIO

                        // Compatibilidad temporal con el modelo anterior.

                        servicio.Horarios = horarios;

                        servicio.Turnos = turnos;

                        #endregion


                        #region INTERVALOS EFECTIVOS GENERALES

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

                        #endregion


                        #region COBERTURA DEL DIA

                        servicio.CoberturaConsolidada =
                            coberturaConsolidada;

                        servicio.CantidadGuardiasRequeridosDia =
                            coberturaConsolidada
                                .Select(x => x.CantidadGuardias)
                                .DefaultIfEmpty(0)
                                .Max();

                        #endregion
                    }
                }

                tx.Commit();

                if (servicio == null)
                {
                    response.isSuccess = false;
                    response.code = 404;
                    response.message = "Servicio no encontrado.";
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
                response.message = "Request inválido.";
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

        #region VALIDACIONES DE PUESTOS

        private static (
            List<ServicioPuestoRequest> Puestos,
            DateTime FechaVigencia,
            List<string> Advertencias,
            bool EsLegado
        ) ValidarConfiguracionPuestos(
            CommitServicioRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            bool esLegado =
                request.Puestos == null ||
                request.Puestos.Count == 0;

            var advertencias = new List<string>();

            #region COMPATIBILIDAD LEGADA

            if (esLegado)
            {
                advertencias.AddRange(
                    ValidarConfiguracion(request));

                DateTime fechaLegada =
                    request.Horarios[0].FechaInicioVigencia.Date;

                if (fechaLegada >= DateTime.MaxValue.Date)
                {
                    throw new ArgumentException(
                        "La fecha de vigencia está fuera del rango permitido.");
                }

                var puestoLegado = new ServicioPuestoRequest
                {
                    ServicioPuestoId = 0,

                    NombrePuesto = "Puesto general",

                    Direccion = request.Direccion,

                    Latitud = request.Latitud,

                    Longitud = request.Longitud,

                    RadioEntradaMetros = request.RadioEntradaMetros,

                    Horarios = request.Horarios,

                    Turnos = request.Turnos
                };

                return
                (
                    new List<ServicioPuestoRequest>
                    {
                puestoLegado
                    },

                    fechaLegada,

                    advertencias,

                    true
                );
            }

            #endregion


            #region VALIDAR COLECCIONES

            if ((request.Horarios?.Count ?? 0) > 0 ||
                (request.Turnos?.Count ?? 0) > 0)
            {
                throw new ArgumentException(
                    "No se permite combinar horarios o turnos generales " +
                    "con la configuración por puestos.");
            }

            var puestos = request.Puestos!.ToList();

            if (puestos.Any(x => x == null))
            {
                throw new ArgumentException(
                    "Existen puestos inválidos.");
            }

            var identificadores = new HashSet<int>();

            DateTime? fechaVigencia = null;

            #endregion


            #region VALIDAR CADA PUESTO

            foreach (var puesto in puestos)
            {
                if (puesto.ServicioPuestoId < 0)
                {
                    throw new ArgumentException(
                        "ServicioPuestoId inválido.");
                }

                if (request.ServicioId == 0 &&
                    puesto.ServicioPuestoId != 0)
                {
                    throw new ArgumentException(
                        "Un servicio nuevo no puede asociar puestos existentes.");
                }

                if (puesto.ServicioPuestoId > 0 &&
                    !identificadores.Add(puesto.ServicioPuestoId))
                {
                    throw new ArgumentException(
                        $"El puesto ID {puesto.ServicioPuestoId} está duplicado.");
                }

                if (string.IsNullOrWhiteSpace(puesto.NombrePuesto) ||
                    puesto.NombrePuesto.Trim().Length > 200)
                {
                    throw new ArgumentException(
                        "Nombre de puesto inválido.");
                }

                if (puesto.Descripcion?.Length > 500)
                {
                    throw new ArgumentException(
                        $"La descripción del puesto '{puesto.NombrePuesto}' " +
                        "excede los 500 caracteres.");
                }

                ValidarGeolocalizacionPuesto(puesto);

                // Reutilizar todas las validaciones originales
                // del servicio para cada puesto de forma independiente.

                var configuracionIndividual = new CommitServicioRequest
                {
                    ServicioId = request.ServicioId,
                    ClienteId = request.ClienteId,
                    NombreServicio = request.NombreServicio,
                    Descripcion = request.Descripcion,
                    TipoServicioId = request.TipoServicioId,
                    IdActividadServ = request.IdActividadServ,
                    Direccion = request.Direccion,
                    Latitud = request.Latitud,
                    Longitud = request.Longitud,
                    RadioEntradaMetros = request.RadioEntradaMetros,
                    EsEventual = request.EsEventual,

                    Horarios = puesto.Horarios,

                    Turnos = puesto.Turnos
                };

                try
                {
                    var advertenciasPuesto =
                        ValidarConfiguracion(configuracionIndividual);

                    advertencias.AddRange(
                        advertenciasPuesto.Select(
                            x => $"Puesto '{puesto.NombrePuesto}': {x}"));
                }
                catch (ArgumentException ex)
                {
                    throw new ArgumentException(
                        $"Puesto '{puesto.NombrePuesto}': {ex.Message}",
                        ex);
                }

                DateTime fechaPuesto =
                    puesto.Horarios[0].FechaInicioVigencia.Date;

                if (fechaPuesto >= DateTime.MaxValue.Date)
                {
                    throw new ArgumentException(
                        $"Puesto '{puesto.NombrePuesto}': " +
                        "fecha de vigencia fuera del rango permitido.");
                }

                if (!fechaVigencia.HasValue)
                {
                    fechaVigencia = fechaPuesto;
                }
                else if (fechaVigencia.Value != fechaPuesto)
                {
                    throw new ArgumentException(
                        "Todos los puestos de una misma operación " +
                        "deben compartir la fecha de inicio de vigencia.");
                }
            }

            #endregion

            if (!fechaVigencia.HasValue)
            {
                throw new ArgumentException(
                    "No se identificó la fecha de inicio de vigencia.");
            }

            return
            (
                puestos,
                fechaVigencia.Value,
                advertencias,
                false
            );
        }


        #region VALIDAR GEOLOCALIZACION DEL PUESTO

        private static void ValidarGeolocalizacionPuesto(
            ServicioPuestoRequest puesto)
        {
            if (!puesto.Latitud.HasValue ||
                !puesto.Longitud.HasValue ||
                !puesto.RadioEntradaMetros.HasValue)
            {
                throw new ArgumentException(
                    $"Puesto '{puesto.NombrePuesto}': " +
                    "latitud, longitud y radio son obligatorios.");
            }

            if (puesto.Latitud.Value < -90 ||
                puesto.Latitud.Value > 90)
            {
                throw new ArgumentException(
                    $"Puesto '{puesto.NombrePuesto}': latitud fuera de rango.");
            }

            if (puesto.Longitud.Value < -180 ||
                puesto.Longitud.Value > 180)
            {
                throw new ArgumentException(
                    $"Puesto '{puesto.NombrePuesto}': longitud fuera de rango.");
            }

            if (puesto.RadioEntradaMetros.Value <= 0)
            {
                throw new ArgumentException(
                    $"Puesto '{puesto.NombrePuesto}': " +
                    "el radio debe ser mayor a cero.");
            }
        }

        #endregion


        #region CALCULAR COBERTURA MAXIMA SEMANAL

        private static int CalcularCoberturaMaximaSemanal(
            IEnumerable<ServicioPuestoRequest> puestos)
        {
            var eventos = new SortedDictionary<int, long>();

            void AgregarEvento(
                int minuto,
                long cantidad)
            {
                if (eventos.TryGetValue(minuto, out long acumulado))
                {
                    eventos[minuto] =
                        checked(acumulado + cantidad);
                }
                else
                {
                    eventos[minuto] = cantidad;
                }
            }

            foreach (var puesto in puestos)
            {
                foreach (var turno in puesto.Turnos)
                {
                    var intervalo = ObtenerIntervaloSemanal(
                        turno.DiaSemana,
                        turno.HoraEntrada,
                        turno.HoraSalida,
                        turno.CruzaDia);

                    long cantidad = turno.CantidadGuardias;

                    if (intervalo.Fin <= MinutosSemana)
                    {
                        AgregarEvento(
                            intervalo.Inicio,
                            cantidad);

                        AgregarEvento(
                            intervalo.Fin,
                            -cantidad);
                    }
                    else
                    {
                        // Segmento correspondiente al final del domingo.

                        AgregarEvento(
                            intervalo.Inicio,
                            cantidad);

                        AgregarEvento(
                            MinutosSemana,
                            -cantidad);

                        // Continuación durante el lunes siguiente.

                        AgregarEvento(
                            0,
                            cantidad);

                        AgregarEvento(
                            intervalo.Fin - MinutosSemana,
                            -cantidad);
                    }
                }
            }

            long coberturaActual = 0;

            long coberturaMaxima = 0;

            foreach (var evento in eventos)
            {
                coberturaActual =
                    checked(coberturaActual + evento.Value);

                coberturaMaxima =
                    Math.Max(coberturaMaxima, coberturaActual);
            }

            return checked((int)coberturaMaxima);
        }

        #endregion

        #endregion

        #region REQUISITOS DE PUESTOS

        #region VALIDAR REQUISITOS

        private static void ValidarRequisitosPuesto(
            ServicioPuestoRequest puesto)
        {
            var requisitos = puesto.Requisitos;

            if (requisitos == null)
                return;

            string prefijo =
                $"Puesto '{puesto.NombrePuesto}': ";

            if (requisitos.Equipo == null ||
                requisitos.Documentos == null ||
                requisitos.Consignas == null)
            {
                throw new ArgumentException(
                    prefijo + "Las colecciones de requisitos son inválidas.");
            }

            #region VALIDAR EQUIPO

            var equiposRegistrados =
                new HashSet<(int IdObjeto, string Descripcion, string Serie)>();

            foreach (var equipo in requisitos.Equipo)
            {
                if (equipo == null)
                {
                    throw new ArgumentException(
                        prefijo + "Existe un requisito de equipo inválido.");
                }

                if (equipo.IdObjeto <= 0)
                {
                    throw new ArgumentException(
                        prefijo + "IdObjeto inválido.");
                }

                if (equipo.Cantidad <= 0)
                {
                    throw new ArgumentException(
                        prefijo + "La cantidad de equipo debe ser mayor a cero.");
                }

                string? descripcion =
                    string.IsNullOrWhiteSpace(equipo.DescripcionEquipo)
                        ? null
                        : equipo.DescripcionEquipo.Trim();

                string? numeroSerie =
                    string.IsNullOrWhiteSpace(equipo.NumeroSerie)
                        ? null
                        : equipo.NumeroSerie.Trim();

                if (descripcion?.Length > 200)
                {
                    throw new ArgumentException(
                        prefijo + "La descripción del equipo excede 200 caracteres.");
                }

                if (numeroSerie?.Length > 100)
                {
                    throw new ArgumentException(
                        prefijo + "El número de serie excede 100 caracteres.");
                }

                if (numeroSerie != null)
                {
                    if (!equipo.RequiereNumeroSerie)
                    {
                        throw new ArgumentException(
                            prefijo + "El equipo con serie específica " +
                            "debe requerir número de serie.");
                    }

                    if (equipo.Cantidad != 1)
                    {
                        throw new ArgumentException(
                            prefijo + "El equipo con serie específica " +
                            "debe tener cantidad igual a uno.");
                    }
                }

                var identificador =
                (
                    equipo.IdObjeto,

                    numeroSerie == null
                        ? descripcion?.ToUpperInvariant() ?? string.Empty
                        : string.Empty,

                    numeroSerie?.ToUpperInvariant() ?? string.Empty
                );

                if (!equiposRegistrados.Add(identificador))
                {
                    throw new ArgumentException(
                        prefijo + "Existe un requisito de equipo duplicado.");
                }
            }

            #endregion


            #region VALIDAR PERFIL

            if (requisitos.Perfil != null)
            {
                var perfil = requisitos.Perfil;

                if (perfil.EscolaridadId.HasValue &&
                    perfil.EscolaridadId.Value <= 0)
                {
                    throw new ArgumentException(
                        prefijo + "EscolaridadId inválido.");
                }

                if (!perfil.EscolaridadId.HasValue &&
                    string.IsNullOrWhiteSpace(perfil.DescripcionPerfil))
                {
                    throw new ArgumentException(
                        prefijo + "El perfil no contiene requisitos.");
                }

                if (perfil.DescripcionPerfil?.Length > 1000)
                {
                    throw new ArgumentException(
                        prefijo + "La descripción del perfil excede 1000 caracteres.");
                }
            }

            #endregion


            #region VALIDAR DOCUMENTOS

            var documentosRegistrados = new HashSet<int>();

            foreach (var documento in requisitos.Documentos)
            {
                if (documento == null || documento.IdDocumento <= 0)
                {
                    throw new ArgumentException(
                        prefijo + "Existe un requisito documental inválido.");
                }

                if (!documentosRegistrados.Add(documento.IdDocumento))
                {
                    throw new ArgumentException(
                        prefijo + $"El documento ID {documento.IdDocumento} " +
                        "está duplicado.");
                }

                if (documento.DescripcionRequisito?.Length > 500)
                {
                    throw new ArgumentException(
                        prefijo + "La descripción documental excede 500 caracteres.");
                }
            }

            #endregion


            #region VALIDAR CONSIGNAS

            var ordenes = new HashSet<int>();

            foreach (var consigna in requisitos.Consignas)
            {
                if (consigna == null)
                {
                    throw new ArgumentException(
                        prefijo + "Existe una consigna inválida.");
                }

                if (consigna.Orden <= 0 ||
                    !ordenes.Add(consigna.Orden))
                {
                    throw new ArgumentException(
                        prefijo + "El orden de las consignas es inválido o está duplicado.");
                }

                if (string.IsNullOrWhiteSpace(consigna.Descripcion) ||
                    consigna.Descripcion.Trim().Length > 2000)
                {
                    throw new ArgumentException(
                        prefijo + "La descripción de la consigna es inválida.");
                }
            }

            #endregion
        }

        #endregion


        #region PERSISTIR REQUISITOS

        private async Task PersistirRequisitosPuestoAsync(
            SqlConnection conn,
            SqlTransaction tx,
            long servicioPuestoVigenciaId,
            long? vigenciaAnteriorId,
            ServicioPuestoRequisitosRequest? requisitos,
            CancellationToken ct)
        {
            CommandDefinition CrearComando(
                string sql,
                object? parametros = null)
            {
                return new CommandDefinition(
                    sql,
                    parametros,
                    transaction: tx,
                    cancellationToken: ct);
            }

            #region HEREDAR REQUISITOS

            if (requisitos == null)
            {
                if (!vigenciaAnteriorId.HasValue)
                    return;

                const string sqlHeredar = @"

UPDATE N

SET RequisitosConfigurados = A.RequisitosConfigurados

FROM dbo.Servicios_Puestos_Vigencias N

INNER JOIN dbo.Servicios_Puestos_Vigencias A
    ON A.ServicioPuestoVigenciaId = @VigenciaAnteriorId
    AND A.ServicioPuestoId = N.ServicioPuestoId

WHERE N.ServicioPuestoVigenciaId = @VigenciaNuevaId;


INSERT INTO dbo.Servicios_Puestos_RequisitosEquipo
(
    ServicioPuestoVigenciaId,
    IdObjeto,
    DescripcionEquipo,
    Cantidad,
    RequiereNumeroSerie,
    NumeroSerie
)
SELECT
    @VigenciaNuevaId,
    IdObjeto,
    DescripcionEquipo,
    Cantidad,
    RequiereNumeroSerie,
    NumeroSerie

FROM dbo.Servicios_Puestos_RequisitosEquipo

WHERE ServicioPuestoVigenciaId = @VigenciaAnteriorId;


INSERT INTO dbo.Servicios_Puestos_RequisitosPerfil
(
    ServicioPuestoVigenciaId,
    EscolaridadId,
    DescripcionPerfil
)
SELECT
    @VigenciaNuevaId,
    EscolaridadId,
    DescripcionPerfil

FROM dbo.Servicios_Puestos_RequisitosPerfil

WHERE ServicioPuestoVigenciaId = @VigenciaAnteriorId;


INSERT INTO dbo.Servicios_Puestos_RequisitosDocumentos
(
    ServicioPuestoVigenciaId,
    IdDocumento,
    RequiereVigencia,
    RequiereExpedicion,
    DescripcionRequisito
)
SELECT
    @VigenciaNuevaId,
    IdDocumento,
    RequiereVigencia,
    RequiereExpedicion,
    DescripcionRequisito

FROM dbo.Servicios_Puestos_RequisitosDocumentos

WHERE ServicioPuestoVigenciaId = @VigenciaAnteriorId;


INSERT INTO dbo.Servicios_Puestos_Consignas
(
    ServicioPuestoVigenciaId,
    Orden,
    Descripcion,
    EsObligatoria,
    RequiereEnterado
)
SELECT
    @VigenciaNuevaId,
    Orden,
    Descripcion,
    EsObligatoria,
    RequiereEnterado

FROM dbo.Servicios_Puestos_Consignas

WHERE ServicioPuestoVigenciaId = @VigenciaAnteriorId;";

                await conn.ExecuteAsync(
                    CrearComando(
                        sqlHeredar,
                        new
                        {
                            VigenciaNuevaId = servicioPuestoVigenciaId,
                            VigenciaAnteriorId = vigenciaAnteriorId.Value
                        }));

                return;
            }

            #endregion


            #region REGISTRAR EQUIPO

            const string sqlEquipo = @"
INSERT INTO dbo.Servicios_Puestos_RequisitosEquipo
(
    ServicioPuestoVigenciaId,
    IdObjeto,
    DescripcionEquipo,
    Cantidad,
    RequiereNumeroSerie,
    NumeroSerie
)
SELECT
    @ServicioPuestoVigenciaId,
    O.IdObjeto,
    @DescripcionEquipo,
    @Cantidad,
    @RequiereNumeroSerie,
    @NumeroSerie

FROM dbo.CAT_OBJETO_RESGUARDO O

WHERE O.IdObjeto = @IdObjeto
  AND O.Estatus = 1;";

            foreach (var equipo in requisitos.Equipo)
            {
                int registros = await conn.ExecuteAsync(
                    CrearComando(
                        sqlEquipo,
                        new
                        {
                            ServicioPuestoVigenciaId =
                                servicioPuestoVigenciaId,

                            equipo.IdObjeto,

                            DescripcionEquipo =
                                string.IsNullOrWhiteSpace(
                                    equipo.DescripcionEquipo)
                                ? null
                                : equipo.DescripcionEquipo.Trim(),

                            equipo.Cantidad,
                            equipo.RequiereNumeroSerie,

                            NumeroSerie =
                                string.IsNullOrWhiteSpace(equipo.NumeroSerie)
                                ? null
                                : equipo.NumeroSerie.Trim()
                        }));

                if (registros != 1)
                {
                    throw new ArgumentException(
                        $"El objeto de resguardo ID {equipo.IdObjeto} " +
                        "no existe o está inactivo.");
                }
            }

            #endregion


            #region REGISTRAR PERFIL

            if (requisitos.Perfil != null)
            {
                var perfil = requisitos.Perfil;

                const string sqlPerfil = @"
INSERT INTO dbo.Servicios_Puestos_RequisitosPerfil
(
    ServicioPuestoVigenciaId,
    EscolaridadId,
    DescripcionPerfil
)
SELECT
    @ServicioPuestoVigenciaId,
    @EscolaridadId,
    @DescripcionPerfil

WHERE
    @EscolaridadId IS NULL

    OR EXISTS
    (
        SELECT 1

        FROM dbo.CAT_ESCOLARIDADES

        WHERE ID = @EscolaridadId
    );";

                int registros = await conn.ExecuteAsync(
                    CrearComando(
                        sqlPerfil,
                        new
                        {
                            ServicioPuestoVigenciaId =
                                servicioPuestoVigenciaId,

                            perfil.EscolaridadId,

                            DescripcionPerfil =
                                string.IsNullOrWhiteSpace(
                                    perfil.DescripcionPerfil)
                                ? null
                                : perfil.DescripcionPerfil.Trim()
                        }));

                if (registros != 1)
                {
                    throw new ArgumentException(
                        "La escolaridad requerida no existe.");
                }
            }

            #endregion


            #region REGISTRAR DOCUMENTOS

            const string sqlDocumento = @"
INSERT INTO dbo.Servicios_Puestos_RequisitosDocumentos
(
    ServicioPuestoVigenciaId,
    IdDocumento,
    RequiereVigencia,
    RequiereExpedicion,
    DescripcionRequisito
)
SELECT
    @ServicioPuestoVigenciaId,
    D.ID,
    D.VENCE,
    D.EXPEDICION,
    @DescripcionRequisito

FROM dbo.CAT_DOCUMENTOS D

WHERE D.ID = @IdDocumento;";

            foreach (var documento in requisitos.Documentos)
            {
                int registros = await conn.ExecuteAsync(
                    CrearComando(
                        sqlDocumento,
                        new
                        {
                            ServicioPuestoVigenciaId =
                                servicioPuestoVigenciaId,

                            documento.IdDocumento,

                            DescripcionRequisito =
                                documento.DescripcionRequisito?.Trim()
                        }));

                if (registros != 1)
                {
                    throw new ArgumentException(
                        $"El documento ID {documento.IdDocumento} no existe.");
                }
            }

            #endregion


            #region REGISTRAR CONSIGNAS

            const string sqlConsigna = @"
INSERT INTO dbo.Servicios_Puestos_Consignas
(
    ServicioPuestoVigenciaId,
    Orden,
    Descripcion,
    EsObligatoria,
    RequiereEnterado
)
VALUES
(
    @ServicioPuestoVigenciaId,
    @Orden,
    @Descripcion,
    @EsObligatoria,
    @RequiereEnterado
);";

            foreach (var consigna in requisitos.Consignas
                .OrderBy(x => x.Orden))
            {
                await conn.ExecuteAsync(
                    CrearComando(
                        sqlConsigna,
                        new
                        {
                            ServicioPuestoVigenciaId =
                                servicioPuestoVigenciaId,

                            consigna.Orden,

                            Descripcion =
                                consigna.Descripcion.Trim(),

                            consigna.EsObligatoria,
                            consigna.RequiereEnterado
                        }));
            }

            #endregion


            #region CONFIRMAR CONFIGURACION DE REQUISITOS

            const string sqlConfirmar = @"
UPDATE dbo.Servicios_Puestos_Vigencias

SET RequisitosConfigurados = 1

WHERE ServicioPuestoVigenciaId = @ServicioPuestoVigenciaId;";

            await conn.ExecuteAsync(
                CrearComando(
                    sqlConfirmar,
                    new
                    {
                        ServicioPuestoVigenciaId =
                            servicioPuestoVigenciaId
                    }));

            #endregion
        }

        #endregion

        #endregion

    }
}