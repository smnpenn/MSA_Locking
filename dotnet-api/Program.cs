using Microsoft.EntityFrameworkCore;
using Repository;
using Entities;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddDbContext<BookingDbContext>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DefaultConnection")));

// Hinzugefügt um Docker Environment zum Laufen zu bringen
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
builder.Services.AddCors(options =>
{
    options.AddPolicy("UiCors", policy =>
        policy.WithOrigins("http://localhost")   // UI-Origin
              .AllowAnyHeader()
              .AllowAnyMethod()
    );
});

var app = builder.Build();

using var scope = app.Services.CreateScope();
using var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();

// Migrations anwenden, Database Clearen bei Bedarf
db.Database.EnsureDeleted();
db.Database.EnsureCreated();
db.Database.Migrate();
Console.WriteLine("Created db!");

app.UseCors("UiCors");
app.UseHttpsRedirection();

MapOptimisticLockingApi(app);

MapPessemisticLockingApi(app);

app.Run();

static void MapOptimisticLockingApi(WebApplication app)
{
    const string optimisticUrlPath = "optimistic";

    MapBookingApi(app, optimisticUrlPath);

    app.MapPost(
    $"/{optimisticUrlPath}/booking",
    (Booking booking) =>
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();

        // unfortunately we cannot guarantee that all locations which might
        // evaluate to false here are not somehow offered to our customers
        // (e.g.: shared links in social medias, clients that are working
        // with old data ... )
        // Therefore this check is crucial
        // comment out to test optimistic locking behavior (to basically simulate parallel requests)
        if (IsInvalidBooking(booking, db))
        {
            return Results.Conflict("The room is not available for the selected time frame.");
        }

        db.Booking.Add(booking);
        db.SaveChanges();
        return Results.Created(
            $"/optimistic/booking/{booking.Id}",
            booking);
    })
    .WithName($"{optimisticUrlPath}CreateBooking");

    app.MapGet(
        "/optimistic/bookingconfirmation",
        () =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var confirmation = db.Confirmation;
            return !confirmation?.Any() ?? true ?
                Results.NoContent() :
                Results.Ok(confirmation.ToList());
        })
        .WithName("OptimisticGetAllBookingConfirmation");

    app.MapGet(
        "/optimistic/bookingconfirmation/{id}",
        (int id) =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var confirmation = db.Confirmation.Where(c => c.BookingId == id).FirstOrDefault();
            return confirmation == null ?
                Results.NotFound() :
                Results.Ok(new { Id = id, Status = "Confirmed" });
        })
        .WithName("OptimisticGetSpecificBookingConfirmation");

    app.MapPost(
        "/optimistic/bookingconfirmation",
        (BookingConfirmation bookingConfirmation) =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();

            using var tx = db.Database.BeginTransaction();

            try
            {
                var booking = db.Booking.FirstOrDefault(b => b.Id == bookingConfirmation.BookingId) ?? throw new Exception("Booking nicht gefunden.");

                // Booking auf Confirmed setzen und Confirmation anlegen
                // Optimistic Locking via Exclude Constraint auf Booking (RoomId + Zeitraum + Status = Confirmed) (siehe Migration: AddOverlapConstraints)
                booking.Status = "Confirmed";
                db.Confirmation.Add(bookingConfirmation);
                db.SaveChanges();

                tx.Commit();
                return Results.Created(
                    $"/optimistic/bookingconfirmation/{bookingConfirmation.Id}",
                    bookingConfirmation);
            }
            catch (DbUpdateException ex)
            {
                tx.Rollback();
                
                var pgEx = ex.GetBaseException() as Npgsql.PostgresException;
                // Exclusion violation (overlap) -> SQLSTATE 23P01
                if (pgEx != null && pgEx.SqlState == "23P01")
                {
                    // Booking Löschen?
                    var booking = db.Booking.Find(bookingConfirmation.BookingId);
                    if( booking != null)
                    {
                        db.Booking.Remove(booking);
                        db.SaveChanges();
                    }

                    return Results.Conflict("Zeitfenster überschneidet sich mit einem bestehenden Lock/Booking.");
                }
                throw;
            }
        })
        .WithName("OptimisticCreateBookingConfirmation");
}

static void MapPessemisticLockingApi(WebApplication app)
{
    const string pessemisticUrlPath = "pessemistic";

    MapBookingApi(app, pessemisticUrlPath);

    app.MapPost(
    $"/{pessemisticUrlPath}/booking",
    (Booking newBooking) =>
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();

        // unfortunately we cannot guarantee that all locations which might
        // evaluate to false here are not somehow offered to our customers
        // (e.g.: shared links in social medias, clients that are working
        // with old data ... )
        // Therefore this check is crucial
        if (IsInvalidBooking(newBooking, db))
        {
            return Results.Conflict("The room is not available for the selected time frame.");
        }

        using var tx = db.Database.BeginTransaction();

        try
        {
            // Booking anlegen
            db.Booking.Add(newBooking);
            db.SaveChanges(); // booking.Id setzen

            // Lock mit gleichem Intervall anlegen
            // Das Lock ist notwendig, falls die Requests zeitgleich reinkommen und der obere Check nicht greift
            // Das Lock funktioniert über eine Exclusion Constraint auf RoomLock (RoomId + Zeitraum) (siehe Migration: AddOverlapConstraints)
            var roomLock = new RoomLock
            {
                RoomId = newBooking.RoomId,
                BookingId = newBooking.Id,
                Start = newBooking.Start,
                Finish = newBooking.Finish
            };
            db.PessimisticLock.Add(roomLock);
            db.SaveChanges();

            tx.Commit();
            return Results.Created($"/{pessemisticUrlPath}/booking/{newBooking.Id}", newBooking);
        }
        catch (DbUpdateException ex)
        {
            tx.Rollback();
            var pgEx = ex.GetBaseException() as Npgsql.PostgresException;
            // Exclusion violation (overlap) -> SQLSTATE 23P01
            if (pgEx != null && pgEx.SqlState == "23P01")
                return Results.Conflict("Zeitfenster überschneidet sich mit einem bestehenden Lock/Booking.");
            if (pgEx != null && pgEx.SqlState == "23505")
                return Results.Conflict("Konflikt (unique).");
            throw;
        }
    })
    .WithName($"{pessemisticUrlPath}CreateBooking");

    app.MapGet(
        "/pessemistic/bookingconfirmation",
        () =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var confirmation = db.Confirmation;
            return !confirmation?.Any() ?? true ?
                Results.NoContent() :
                Results.Ok(confirmation.ToList());
        })
        .WithName("PessemisticGetAllBookingConfirmation");

    app.MapGet(
        "/pessemistic/bookingconfirmation/{id}",
        (int id) =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var confirmation = db.Confirmation.Where(c => c.BookingId == id).FirstOrDefault();
            return confirmation == null ?
                Results.NotFound() :
                Results.Ok(new { Id = id, Status = "Confirmed" });
        })
        .WithName("PessemisticGetSpecificBookingConfirmation");

    app.MapPost(
        "/pessemistic/bookingconfirmation",
        (BookingConfirmation bookingConfirmation) =>
        {
            // This can usually not fail as we are usip/booking/ng pessimistic locking
            // When this crashes it means that some infratsructure problem occurred
            // When the confirmation is not written it is indiacating that the transaction
            // flow was abortzed unexpectedly
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            using var tx = db.Database.BeginTransaction();

            try
            {
                // Entities laden (Exceptions fliegen nur bei fehlerhaften Daten)
                Booking booking = db.Booking.FirstOrDefault(b => b.Id == bookingConfirmation.BookingId) ?? throw new Exception("Kein Lock auf Room");
                RoomLock roomLock = db.PessimisticLock.FirstOrDefault(e => e.BookingId == bookingConfirmation.BookingId) ?? throw new Exception("Kein Lock auf Room");

                // Lösche Lock, erstelle Confirmation und Status-Update der Buchung
                db.PessimisticLock.Remove(roomLock);
                db.Confirmation.Add(bookingConfirmation);
                booking.Status = "Confirmed";

                db.SaveChanges();
                tx.Commit();

                return Results.Created(
                $"/pessemistic/bookingconfirmation/{bookingConfirmation.Id}",
                bookingConfirmation);
            }
            catch (Exception ex)
            {
                tx.Rollback();
                return Results.InternalServerError(ex.Message);
            }
        })
        .WithName("PessemisticCreateBookingConfirmation");
}

static void MapBookingApi(WebApplication app, string apiSubpath)
{
    app.MapGet(
        $"/{apiSubpath}/booking",
        () =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var bookings = db.Booking;
            return !bookings?.Any() ?? true ?
                Results.NoContent() :
                Results.Ok(bookings.ToList());
        })
        .WithName($"{apiSubpath}GetAllBookings");

    app.MapGet(
        $"/{apiSubpath}/booking/{{id}}",
        (long id) =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var booking = db.Booking.Find(id);
            return booking == null ?
                Results.NotFound() :
                Results.Ok(booking);
        })
        .WithName($"{apiSubpath}GetSpecificBooking");

    app.MapDelete(
        $"/{apiSubpath}/booking/{{id}}",
        (long id) =>
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BookingDbContext>();
            var booking = db.Booking.Find(id);
            if (booking == null)
            {
                return Results.NotFound();
            }
            db.Booking.Remove(booking);

            RoomLock? roomLock = db.PessimisticLock.FirstOrDefault(l => l.BookingId == id);

            if( roomLock != null)
            {
                db.PessimisticLock.Remove(roomLock);
            }

            db.SaveChanges();
            return Results.NoContent();
        })
        .WithName($"{apiSubpath}DeleteBooking");
}

static bool IsInvalidBooking(Booking booking, BookingDbContext db)
{
    // here are a couple of expensive checks  like:
    // checking if the location was already banned from the platform
    // (e.g.: as a consequence of bad feedback).
    // checking if authorities locked this location
    // (e.g.: risk of life and health)
    // checking if the location was already shut down
    // ...

    // Überprüfen, ob es bereits ein Booking gibt für den Zeitraum
    return db.Booking.Any(b =>
        b.RoomId == booking.RoomId &&
        ((booking.Start >= b.Start && booking.Start < b.Finish) ||
         (booking.Finish > b.Start && booking.Finish <= b.Finish) ||
         (booking.Start <= b.Start && booking.Finish >= b.Finish)));
}