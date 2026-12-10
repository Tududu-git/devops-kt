using Npgsql;
using StackExchange.Redis;
using static WebApplication2.WeatherForecast;
namespace WebApplication2
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // Add services to the container.

            builder.Services.AddControllers();
            // Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
            builder.Services.AddOpenApi();

            var connectionString = builder.Configuration.GetConnectionString("Default")
                ?? throw new InvalidOperationException(
                    "Connection string 'Default' is missing. Configure ConnectionStrings:Default.");
            builder.Services.AddNpgsqlDataSource(connectionString);

            var redisConnection = builder.Configuration["Redis:ConnectionString"]
                ?? throw new InvalidOperationException("Redis:ConnectionString не задан.");
            builder.Services.AddSingleton<IConnectionMultiplexer>(
                _ => ConnectionMultiplexer.Connect(redisConnection));

            var app = builder.Build();

            var dataSource = app.Services.GetRequiredService<NpgsqlDataSource>();

            const string initSql = """
                CREATE TABLE IF NOT EXISTS users (
                    login TEXT PRIMARY KEY,
                    password TEXT NOT NULL,
                    favorite INTEGER[] NOT NULL DEFAULT ARRAY[]::INTEGER[]
                );

                CREATE TABLE IF NOT EXISTS sessions (
                    session_id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
                    user_login TEXT NOT NULL REFERENCES users(login) ON DELETE CASCADE,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
                    expires_at TIMESTAMPTZ NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_sessions_user_login
                    ON sessions(user_login);
                CREATE INDEX IF NOT EXISTS idx_sessions_expires_at
                    ON sessions(expires_at);
                """;

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await using var command = dataSource.CreateCommand(initSql);
                    await command.ExecuteNonQueryAsync();
                    break;
                }
                catch (NpgsqlException) when (attempt < 10)
                {
                    app.Logger.LogWarning("База данных ещё не готова, попытка {Attempt}/10", attempt);
                    await Task.Delay(TimeSpan.FromSeconds(2));
                }
            }

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.MapOpenApi();
            }

            app.UseHttpsRedirection();

            app.UseAuthorization();


            app.MapControllers();

            app.MapPost("/bookstore/reg", async (
                User user,
                HttpContext context,
                NpgsqlDataSource db,
                IConnectionMultiplexer redis,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    await User.CreateAsync(user.login, user.password, db, cancellationToken);
                    var sessionId = await User.CreateSessionAsync(
                        user.login, user.password, db, cancellationToken);

                    if (sessionId is null)
                        return Results.Problem("Не удалось создать сессию.");

                    var sessionCacheKey = $"user:{user.login}:sessions";
                    var sessionCache = redis.GetDatabase();
                    await sessionCache.SetAddAsync(sessionCacheKey, sessionId.Value.ToString("D"));
                    await sessionCache.KeyExpireAsync(sessionCacheKey, TimeSpan.FromDays(30));
                    SetSessionCookie(context, sessionId.Value);
                    return Results.Ok(new { sessionKey = sessionId.Value });
                }
                catch (ArgumentException ex)
                {
                    return Results.BadRequest(new { message = ex.Message });
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    return Results.BadRequest(new { message = "Неверные данные: логин уже занят." });
                }
            });

            app.MapPost("/bookstore/login", async (
                User credentials,
                HttpContext context,
                NpgsqlDataSource db,
                IConnectionMultiplexer redis,
                CancellationToken cancellationToken) =>
            {
                var sessionId = await User.CreateSessionAsync(
                    credentials.login, credentials.password, db, cancellationToken);

                if (sessionId is null)
                    return Results.Json(
                        new { message = "Неверный логин или пароль." },
                        statusCode: StatusCodes.Status401Unauthorized);

                var sessionCacheKey = $"user:{credentials.login}:sessions";
                var sessionCache = redis.GetDatabase();
                await sessionCache.SetAddAsync(sessionCacheKey, sessionId.Value.ToString("D"));
                await sessionCache.KeyExpireAsync(sessionCacheKey, TimeSpan.FromDays(30));
                SetSessionCookie(context, sessionId.Value);
                return Results.Ok(new { sessionKey = sessionId.Value });
            });

            app.MapPost("/bookstore/exit", async (
                HttpContext context,
                NpgsqlDataSource db,
                IConnectionMultiplexer redis,
                CancellationToken cancellationToken) =>
            {
                var cookieValue = context.Request.Cookies[SessionCookieName];
                if (!Guid.TryParse(cookieValue, out var sessionId))
                    return Results.Json(
                        new { message = "Неверные данные сессии." },
                        statusCode: StatusCodes.Status401Unauthorized);

                var userLogin = await User.EndSessionAsync(sessionId, db, cancellationToken);
                context.Response.Cookies.Delete(SessionCookieName, new CookieOptions
                {
                    HttpOnly = true,
                    Secure = context.Request.IsHttps,
                    SameSite = SameSiteMode.Lax,
                    Path = "/"
                });

                if (userLogin is null)
                    return Results.Json(
                        new { message = "Неверные данные сессии." },
                        statusCode: StatusCodes.Status401Unauthorized);

                var cache = redis.GetDatabase();
                await cache.SetRemoveAsync(
                    $"user:{userLogin}:sessions",
                    sessionId.ToString("D"));

                return Results.Ok(new
                {
                    message = "Сессия завершена.",
                    sessionKey = sessionId,
                    sessionActive = false
                });
            });

            app.Run();
        }

        private const string SessionCookieName = "session_id";

        private static void SetSessionCookie(HttpContext context, Guid sessionId)
        {
            context.Response.Cookies.Append(SessionCookieName, sessionId.ToString("D"), new CookieOptions
            {
                HttpOnly = true,
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                Expires = DateTimeOffset.UtcNow.AddDays(30)
            });
        }
    }
}

