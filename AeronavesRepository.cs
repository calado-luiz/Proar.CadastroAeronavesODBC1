using Proar.CadastroAeronaves.Worker.Configuration;
using Proar.CadastroAeronaves.Worker.CronJobs.Base;
using Proar.CadastroAeronaves.Worker.CronJobs.Jobs;
using Proar.CadastroAeronaves.Worker.Integration;
using Proar.CadastroAeronaves.Worker.Integration.Normalization;
using Proar.CadastroAeronaves.Worker.SAP;
using Proar.CadastroAeronaves.Worker.SAP.Schema;
using Proar.CadastroAeronaves.Worker.Setup;
using Serilog;

// ------------------------------------------------------------
// Modo Setup: configuração inicial das credenciais e do caminho do JSON.
// Uso: Proar.CadastroAeronaves.Worker.exe --setup
// ------------------------------------------------------------
if (args.Length > 0 && args[0] == "--setup")
{
    var setupWizard = new SetupWizard();
    int exitCode = await setupWizard.RunAsync();
    return exitCode;
}

// ------------------------------------------------------------
// Modo Diagnóstico: inspeciona configuração e testa conexão DI API.
// Uso: Proar.CadastroAeronaves.Worker.exe --diagnose
// ------------------------------------------------------------
if (args.Length > 0 && args[0] == "--diagnose")
{
    var diagnose = new DiagnoseRunner();
    int exitCode = await diagnose.RunAsync();
    return exitCode;
}

// ------------------------------------------------------------
// Modo Worker (Windows Service)
// ------------------------------------------------------------
// IMPORTANTE: forçamos o ContentRootPath para AppContext.BaseDirectory.
//
// Por padrão, ao rodar via Visual Studio em modo Debug, o .NET aponta o
// ContentRootPath para a pasta do PROJETO (onde está o .csproj), não para
// a pasta do binário (bin/Debug/net8.0/). Isso faz o Host carregar o
// appsettings.json da raiz do projeto — que é apenas o template vazio.
//
// O '--setup', o '--diagnose' e a operação como Windows Service em produção
// usam AppContext.BaseDirectory (pasta do .exe). Padronizamos todos os modos
// nesse mesmo caminho para evitar leituras de fontes diferentes.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "ProarCadastroAeronavesWorker";
});

builder.Services.AddSerilog(config => config
    .ReadFrom.Configuration(builder.Configuration)
    .WriteTo.Console()
    .WriteTo.File(
        path: Path.Combine(AppContext.BaseDirectory, "log", "log-.txt"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 31,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}"));

// Inicializa o acesso estático às configurações
WorkerSettings.SetConfiguration(builder.Configuration);

// ---- Conexão SAP DI API (singleton — preservada para uso futuro: ServiceLayer, BPs, ordens) ----
builder.Services.AddSingleton<ISapConnection, SapConnection>();

// ---- Conexão ODBC ao HANA (singleton) ----
// Usada por TODAS as operações de banco em alto volume (DDL, DML, SELECT) pelas razões:
//   - Suporta prepared statement (DI API não suporta).
//   - Sem overhead COM por chamada (~40ms na DI API → ~1ms no ODBC).
//   - Aceita TRUNCATE/DROP livremente.
// A DI API segue disponível, mas para uso pontual em objetos SAP.
builder.Services.AddSingleton<IHanaOdbcConnection, HanaOdbcConnection>();

// ---- Inicializadores de schema ----
// Registramos as duas implementações de ISchemaInitializer. O startup itera sobre
// TODAS via GetServices<ISchemaInitializer>() e roda cada EnsureSchema(), garantindo
// que tanto a KEEP_ANAC_DADOS quanto as 3 tabelas normalizadas existam.
builder.Services.AddSingleton<ISchemaInitializer, AnacDadosSchemaInitializer>();
builder.Services.AddSingleton<ISchemaInitializer, AeronavesSchemaInitializer>();

// ---- Repositórios ----
builder.Services.AddSingleton<AnacDadosRepository>();
builder.Services.AddSingleton<AeronavesRepository>();

// ---- Normalizador de aeronaves (parse JSON + insert nas 3 tabelas) ----
builder.Services.AddSingleton<IAeronavesNormalizer, AeronavesNormalizer>();

// ---- Processador de arquivos (orquestrador) ----
builder.Services.AddSingleton<IFileProcessor, FileProcessor>();

// ---- Cron Jobs ----
builder.Services.AddCronJob<CadastroAeronavesJob>();

var host = builder.Build();

var startupLogger = host.Services.GetRequiredService<ILogger<Program>>();
startupLogger.LogInformation("Proar.CadastroAeronaves.Worker iniciando.");
startupLogger.LogInformation(
    "ContentRoot: {ContentRoot} | appsettings.json: {AppsettingsPath}",
    builder.Environment.ContentRootPath,
    Path.Combine(builder.Environment.ContentRootPath, "appsettings.json"));

// ------------------------------------------------------------
// Inicialização do schema ANTES de o cron começar a rodar.
// Self-healing: se alguma tabela estiver faltando, é criada aqui.
// Iteramos sobre TODOS os ISchemaInitializer registrados — cada um cuida das
// suas tabelas. Se algum falhar, o worker NÃO inicia para evitar erros em cascata.
// ------------------------------------------------------------
using (var scope = host.Services.CreateScope())
{
    var schemas = scope.ServiceProvider.GetServices<ISchemaInitializer>();

    foreach (var schema in schemas)
    {
        if (!schema.EnsureSchema())
        {
            startupLogger.LogCritical(
                "Falha ao inicializar o schema via {Initializer}. O serviço será encerrado.",
                schema.GetType().Name);
            return 1;
        }
    }
}

startupLogger.LogInformation("Schemas validados. Worker pronto para receber agendamentos.");

host.Run();
return 0;
