using BioChecadorAPI.BackgroundTasks;
using BioChecadorAPI.Data;
using BioChecadorAPI.Services;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

var appDataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "BioChecadorAPI");
Directory.CreateDirectory(appDataDir);

var dpBuilder = builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(appDataDir, "dataprotection-keys")))
    .SetApplicationName("BioChecadorAPI");
if (OperatingSystem.IsWindows())
{
    dpBuilder.ProtectKeysWithDpapi();
}

builder.Services.AddHttpContextAccessor();
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHttpClient("NominaDocApiClient");

builder.Services.Scan(scan => scan
    .FromAssemblyOf<Program>()
    .AddClasses(classes => classes.Where(type =>
        type.Name.EndsWith("Repository") ||
        type.Name.EndsWith("Service")))
    .AsMatchingInterface()
    .WithScopedLifetime());

builder.Services.AddSingleton<IServidorTokenService, ServidorTokenService>();
builder.Services.AddSingleton<IServidorConfigStore, ServidorConfigStore>();
builder.Services.AddSingleton<IEmailData, EmailData>();
builder.Services.AddSingleton<IPushSubscriptionStore, PushSubscriptionStore>();

builder.Services.AddScoped<IServidorContextAccessor, ServidorContextAccessor>();
builder.Services.AddScoped<IDbConnectionData, DbConnectionData>();

builder.Services.AddHostedService<RecordatoriosTurnoWorker>();

var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseRouting();
app.UseHttpsRedirection();
app.UseCors("AllowAll");
app.UseAuthorization();
app.MapControllers();
app.Run();
