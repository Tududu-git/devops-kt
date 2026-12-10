using Npgsql;
using StackExchange.Redis;
using System.Net.Http;

namespace WebApplication1
{
    public class WeatherForecast
    {
        public DateOnly Date { get; set; }

        public int TemperatureC { get; set; }

        public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);

        public string? Summary { get; set; }
    }
    class NewBook 
    {
        public string Name { get; set; }
        public int Price { get; set; }
        public string Author { get; set; }
        public string TextLink { get; set; }
        public int Views { get; set; }
        public NewBook(string name, int price, string author, string textLink, int views)
        {
            Name = name;
            Price = price;
            Author = author;
            TextLink = textLink;
            Views = views;
        }
    }
    class Book : NewBook
    {
        private static readonly object ViewsLock = new();
        public static readonly Dictionary<int, int> PendingViews = new();

        public int Id { get; set; }

        public Book(int id, string name, int price, string author, string textLink, int views)
            : base(name, price, author, textLink, views)
        {
            Id = id;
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
            }
            if (books.Count == 1)
            {
                lock (Book.ViewsLock)
                {
                    if (Book.PendingViews.ContainsKey(books[0].Id))
                    {
                        Book.PendingViews[books[0].Id] += 1;
                    }
                    else
                    {
                        Book.PendingViews.Add(books[0].Id, 1);
                    }
                }
            }
            return books;
        }

        public class ViewsCheckSerivise : BackgroundService
        {
            public static NpgsqlDataSource db = null!;

            protected override async Task ExecuteAsync(CancellationToken stoppingToken)
            {
                using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    Dictionary<int, int> pendingViews;
                    lock (Book.ViewsLock)
                    {
                        pendingViews = new Dictionary<int, int>(Book.PendingViews);
                        Book.PendingViews.Clear();
                    }
                    try
                    {
                        foreach (KeyValuePair<int, int> item in pendingViews)
                        {
                            await using var cmd = db.CreateCommand("UPDATE books SET views = views + $1 WHERE id = $2");
                            cmd.Parameters.AddWithValue(item.Value);
                            cmd.Parameters.AddWithValue(item.Key);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                    catch (PostgresException)
                    {
                        continue;
                    }
                }
            }
        }
    }
}

