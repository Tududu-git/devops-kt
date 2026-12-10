using Npgsql;
using Microsoft.AspNetCore.Identity;

namespace WebApplication2
{
    public class WeatherForecast
    {
        public DateOnly Date { get; set; }

        public int TemperatureC { get; set; }

        public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);

        public string? Summary { get; set; }
    }
    public class User
    {
        public string password { get; set; } = string.Empty;
        public string login { get; set; } = string.Empty;

        private static readonly PasswordHasher<User> PasswordHasher = new();

        // ASP.NET использует пустой конструктор, чтобы создать User из JSON.
        public User()
        {
        }

        public static async Task CreateAsync(
            string login,
            string password,
            NpgsqlDataSource db,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(login))
                throw new ArgumentException("login is required", nameof(login));

            if (string.IsNullOrWhiteSpace(password))
                throw new ArgumentException("password is required", nameof(password));

            if (password.Length < 9)
                throw new ArgumentException("password must contain at least 9 characters", nameof(password));

            var user = new User { login = login };
            var passwordHash = PasswordHasher.HashPassword(user, password);

            await using var command = db.CreateCommand(
                "INSERT INTO users(login, password) VALUES ($1, $2);");
            command.Parameters.AddWithValue(login);
            command.Parameters.AddWithValue(passwordHash);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        public static async Task<Guid?> CreateSessionAsync(
            string login,
            string password,
            NpgsqlDataSource db,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(login) || string.IsNullOrEmpty(password))
                return null;

            string? storedPassword;
            await using (var findUser = db.CreateCommand(
                "SELECT password FROM users WHERE login = $1;"))
            {
                findUser.Parameters.AddWithValue(login);
                storedPassword = (string?)await findUser.ExecuteScalarAsync(cancellationToken);
            }

            if (storedPassword is null)
                return null;

            var user = new User { login = login };
            PasswordVerificationResult verification;
            try
            {
                verification = PasswordHasher.VerifyHashedPassword(user, storedPassword, password);
            }
            catch (FormatException)
            {
                verification = PasswordVerificationResult.Failed;
            }

            if (verification == PasswordVerificationResult.Failed)
                return null;

            await using var createSession = db.CreateCommand("""
                INSERT INTO sessions (user_login, expires_at)
                VALUES ($1, CURRENT_TIMESTAMP + INTERVAL '30 days')
                RETURNING session_id;
                """);
            createSession.Parameters.AddWithValue(login);
            return (Guid)(await createSession.ExecuteScalarAsync(cancellationToken))!;
        }

        public static async Task<string?> EndSessionAsync(
            Guid sessionId,
            NpgsqlDataSource db,
            CancellationToken cancellationToken = default)
        {
            await using var command = db.CreateCommand("""
                DELETE FROM sessions
                WHERE session_id = $1
                RETURNING user_login;
                """);
            command.Parameters.AddWithValue(sessionId);
            return (string?)await command.ExecuteScalarAsync(cancellationToken);
        }
    }
}

