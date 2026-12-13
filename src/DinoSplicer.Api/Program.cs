using DinoSplicer.Api.Data;
using DinoSplicer.Api.Exceptions;
using DinoSplicer.Api.Middleware;
using DinoSplicer.Api.Models;
using DinoSplicer.Api.Observability;
using DinoSplicer.Api.Services;

using FFMpegCore;

using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

const long RequestOverheadBytes = 1024 * 1024;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Register the database context and configure it to use PostgreSQL with snake_case naming
builder.Services.AddDbContext<AppDbContext>((serviceProvider, options) =>
    options.UseNpgsql(serviceProvider.GetRequiredService<IConfiguration>().GetConnectionString("DefaultConnection"))
           .UseSnakeCaseNamingConvention());

// Bind the "VideoUpload" section of appsettings.json to VideoUploadOptions
builder.Services.AddOptions<VideoUploadOptions>().BindConfiguration(VideoUploadOptions.SectionName);

// Bind the "VideoRetention" section; refuse to start with a zero or negative retention or interval
builder.Services.AddOptions<VideoRetentionOptions>()
    .BindConfiguration(VideoRetentionOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Raise the built-in request limits so our own validation and its 400 runs first
builder.Services.AddOptions<KestrelServerOptions>().Configure<IOptions<VideoUploadOptions>>((kestrel, upload) =>
    kestrel.Limits.MaxRequestBodySize = upload.Value.MaxFileSizeBytes + RequestOverheadBytes);
builder.Services.AddOptions<FormOptions>().Configure<IOptions<VideoUploadOptions>>((form, upload) =>
    form.MultipartBodyLengthLimit = upload.Value.MaxFileSizeBytes + RequestOverheadBytes);

// Configure FFmpeg binary resolution (empty folder = look up ffmpeg/ffprobe on PATH)
GlobalFFOptions.Configure(options =>
{
    string? envPath = Environment.GetEnvironmentVariable("FFMPEG_BINARY_PATH");
    options.BinaryFolder = string.IsNullOrEmpty(envPath) ? string.Empty : envPath;

    options.TemporaryFilesFolder = Environment.GetEnvironmentVariable("FFMPEG_TEMP_PATH") ?? Path.GetTempPath();
});

// Open-generic queue resolves an independent Channel<Guid> singleton per job entity type
builder.Services.AddSingleton(typeof(IBackgroundJobQueue<>), typeof(BackgroundJobQueue<>));
builder.Services.AddSingleton<IJobProgressTracker, JobProgressTracker>();
builder.Services.AddSingleton<IVideoAccessCoordinator, VideoAccessCoordinator>();

// Metadata extraction runs in the background so the upload response is not blocked
builder.Services.AddSingleton<IVideoMetadataExtractor, FFProbeVideoMetadataExtractor>();
builder.Services.AddHostedService<VideoProcessingWorker>();

// Splicing runs in the background as well; clients poll the job status
builder.Services.AddSingleton<ISpliceRequestValidator, SpliceRequestValidator>();
builder.Services.AddSingleton<IVideoSplicer, FFMpegVideoSplicer>();
builder.Services.AddSingleton<IContentTypeProvider>(_ =>
{
    FileExtensionContentTypeProvider provider = new();
    provider.Mappings[".mkv"] = "video/x-matroska";
    provider.Mappings[".avi"] = "video/x-msvideo";
    return provider;
});
builder.Services.AddHostedService<SpliceProcessingWorker>();

// Cut requests are validated against the source video before a CutJob is queued
builder.Services.AddSingleton<ICutRequestValidator, CutRequestValidator>();
builder.Services.AddSingleton<IFileSystem, SystemFileSystem>();
builder.Services.AddScoped<IStartupJobRecoveryService, StartupJobRecoveryService>();
builder.Services.AddSingleton<IFFMpegRunner, FFMpegRunner>();
builder.Services.AddSingleton<IVideoCutter, FFMpegVideoCutter>();
builder.Services.AddHostedService<CutProcessingWorker>();

// Compression requests are validated against codec/container rules and source dimensions before a CompressionJob is queued
builder.Services.AddSingleton<ICompressionRequestValidator, CompressionRequestValidator>();
builder.Services.AddSingleton<IVideoCompressor, FFMpegVideoCompressor>();
builder.Services.AddHostedService<CompressionProcessingWorker>();
builder.Services.AddScoped<IVideoDeletionService, VideoDeletionService>();
builder.Services.AddHostedService<VideoCleanupWorker>();

builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        string message = context.ModelState.Values
            .SelectMany(entry => entry.Errors)
            .Select(error => error.ErrorMessage)
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))
            ?? "The request is invalid.";

        return new BadRequestObjectResult(new ApiError(message, ApiErrorCodes.ValidationFailed));
    };

    options.SuppressMapClientErrors = true;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ISessionContext, HttpContextSessionContext>();

builder.Services.AddExceptionHandler<DomainExceptionHandler>();

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>(DatabaseHealthCheck.Name);

builder.Services.AddSingleton<DinoSplicerMetrics>();

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("DinoSplicer.Api"))
    .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddMeter("System.Runtime")
        .AddMeter(DinoSplicerMetrics.MeterName)
        .AddView(
            "dinosplicer.jobs.duration",
            new ExplicitBucketHistogramConfiguration
            {
                Boundaries = [0.1, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300, 600],
            }
        )
        .AddView(
            "dinosplicer.upload.size",
            new ExplicitBucketHistogramConfiguration
            {
                Boundaries = [65_536, 1_048_576, 10_485_760, 52_428_800, 104_857_600, 262_144_000, 524_288_000],
            }
        )
        .AddPrometheusExporter())
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddSource(DinoSplicerTelemetry.WorkerActivitySourceName));

// Local development CORS policy (Vite frontend)
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("DevCors", policy =>
        {
            policy.WithOrigins("http://localhost:5173")
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        });
    });
}

WebApplication app = builder.Build();

if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
    app.Logger.LogInformation("Applying pending EF Core database migrations...");
    AppDbContext dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await dbContext.Database.MigrateAsync();
    app.Logger.LogInformation("EF Core database migrations applied successfully.");
}

if (app.Configuration.GetValue("Database:RecoverInterruptedJobsOnStartup", true))
{
    await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
    IStartupJobRecoveryService recoveryService = scope.ServiceProvider.GetRequiredService<IStartupJobRecoveryService>();
    await recoveryService.RecoverInterruptedJobsAsync();
}

if (app.Environment.IsDevelopment())
{
    app.UseCors("DevCors");
}

app.UseExceptionHandler(_ => { });

app.UseStatusCodePages(async statusCodeContext =>
{
    HttpResponse response = statusCodeContext.HttpContext.Response;
    await response.WriteAsJsonAsync(ApiError.ForStatusCode(response.StatusCode));
});

app.UseHttpsRedirection();
app.UseMiddleware<SessionCookieMiddleware>();
app.UseAuthorization();
app.MapHealthChecks("/health");
app.MapPrometheusScrapingEndpoint();
app.MapControllers();

app.Run();
