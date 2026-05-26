using Microsoft.EntityFrameworkCore;
using TicketingApi.Data;
using TicketingApi.Entities;
using TicketingApi.Services;

var builder = WebApplication.CreateBuilder(args);

// --- Services --------------------------------------------------------------

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "Ticketing API", Version = "v1" });
});

// SQLite — file-based so the DB survives a restart, but it's just a local file.
var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Data Source=ticketing.db";

builder.Services.AddDbContext<AppDbContext>(opts =>
    opts.UseSqlite(connectionString));

builder.Services.AddScoped<ITicketService, TicketService>();

var app = builder.Build();

// --- Pipeline --------------------------------------------------------------

// ProblemDetails handler for unhandled exceptions.
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Ticketing API v1");
        c.RoutePrefix = "swagger"; // UI at /swagger
    });
}

app.MapControllers();

// --- DB init + seed --------------------------------------------------------

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
    await SeedAsync(db);
}

app.Run();

static async Task SeedAsync(AppDbContext db)
{
    if (await db.Events.AnyAsync()) return;

    var ev = new Event
    {
        Name = "Live Coding Lounge - Friday Night",
        StartsAt = DateTime.UtcNow.AddDays(7),
        TotalSeats = 50,
    };
    for (int i = 0; i < ev.TotalSeats; i++)
    {
        ev.Tickets.Add(new Ticket { Status = TicketStatus.Available });
    }
    db.Events.Add(ev);
    await db.SaveChangesAsync();
}
