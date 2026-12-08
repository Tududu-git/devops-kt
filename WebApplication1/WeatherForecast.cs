using Npgsql;
using StackExchange.Redis;

namespace WebApplication1
{
    public class WeatherForecast
    {
        public DateOnly Date { get; set; }

        public int TemperatureC { get; set; }

        public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);

        public string? Summary { get; set; }
    }

    class Book
    {
        private static readonly object ViewsLock = new();
        private static readonly Dictionary<int, int> PendingViews = new();

        public int Id { get; set; }
        public string Name { get; set; }
        public int Price { get; set; }
        public string Author { get; set; }
        public string TextLink { get; set; }
        public int Views { get; set; }

        public Book(int id, string name, int price, string author, string textLink, int views)
        {
            Id = id;
            Name = name;
            Price = price;
            Author = author;
            TextLink = textLink;
            Views = views;
        }

        private static void RecordView(int bookId)
        {
            lock (ViewsLock)
            {
                PendingViews[bookId] = PendingViews.TryGetValue(bookId, out var count)
                    ? count + 1
                    : 1;
            }
        }

        public static async Task FlushViewsAsync(
            NpgsqlDataSource dataSource,
            CancellationToken cancellationToken)
        {
            KeyValuePair<int, int>[] snapshot;

            lock (ViewsLock)
            {
                snapshot = PendingViews.ToArray();
                PendingViews.Clear();
            }

            if (snapshot.Length == 0)
                return;

            try
            {
                var ids = snapshot.Select(item => item.Key).ToArray();
                var counts = snapshot.Select(item => item.Value).ToArray();

                await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    UPDATE books AS b
                    SET views = b.views + v.amount
                    FROM unnest($1::integer[], $2::integer[]) AS v(id, amount)
                    WHERE b.id = v.id
                    """;
                cmd.Parameters.AddWithValue(ids);
                cmd.Parameters.AddWithValue(counts);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }
            catch
            {
                lock (ViewsLock)
                {
                    foreach (var item in snapshot)
                    {
                        PendingViews[item.Key] = PendingViews.TryGetValue(item.Key, out var current)
                            ? current + item.Value
                            : item.Value;
                    }
                }

                throw;
            }
        }

        public static async Task<List<Book>> GetBooksAsync(
            NpgsqlDataSource dataSource,
            IConnectionMultiplexer redis,
            object? searchArg = null,
            string? searchType = null)
        {
            var sql = searchType switch
            {
                null => "SELECT id, price, author, name, views FROM books",
                "id" => "SELECT id, price, author, name, views FROM books WHERE id = $1",
                "name" => "SELECT id, price, author, name, views FROM books WHERE name = $1",
                "price" => "SELECT id, price, author, name, views FROM books WHERE price = $1",
                "author" => "SELECT id, price, author, name, views FROM books WHERE author = $1",
                _ => throw new ArgumentException("Неизвестный тип поиска", nameof(searchType))
            };

            if (searchType is not null && searchArg is null)
                throw new ArgumentNullException(nameof(searchArg));

            var rows = new List<(int Id, int Price, string Author, string Name, int Views)>();

            await using (var cmd = dataSource.CreateCommand(sql))
            {
                if (searchType is not null)
                    cmd.Parameters.AddWithValue(searchArg!);

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rows.Add((
                        reader.GetInt32(reader.GetOrdinal("id")),
                        reader.GetInt32(reader.GetOrdinal("price")),
                        reader.GetString(reader.GetOrdinal("author")),
                        reader.GetString(reader.GetOrdinal("name")),
                        reader.GetInt32(reader.GetOrdinal("views"))));
                }
            }

            var cache = redis.GetDatabase();
            var books = new List<Book>();

            foreach (var row in rows)
            {
                var cacheKey = $"book:textLink:{row.Id}";
                var cachedLink = await cache.StringGetAsync(cacheKey);
                string link;

                if (cachedLink.HasValue)
                {
                    link = cachedLink.ToString();
                }
                else
                {
                    await using var linkCmd = dataSource.CreateCommand(
                        "SELECT textLink FROM books WHERE id = $1");
                    linkCmd.Parameters.AddWithValue(row.Id);

                    var result = await linkCmd.ExecuteScalarAsync();
                    if (result is not string databaseLink)
                        continue;

                    link = databaseLink;
                    await cache.StringSetAsync(
                        cacheKey,
                        link,
                        expiry: TimeSpan.FromMinutes(5));
                }

                books.Add(new Book(row.Id, row.Name, row.Price, row.Author, link, row.Views));
                RecordView(row.Id);
            }

            return books;
        }
    }

    public sealed class BookViewsFlushService : BackgroundService
    {
        private readonly NpgsqlDataSource _dataSource;
        private readonly ILogger<BookViewsFlushService> _logger;

        public BookViewsFlushService(
            NpgsqlDataSource dataSource,
            ILogger<BookViewsFlushService> logger)
        {
            _dataSource = dataSource;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));

            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        await Book.FlushViewsAsync(_dataSource, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Не удалось сохранить счётчики просмотров книг");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Нормальная остановка фоновой службы.
            }
        }
    }
}

