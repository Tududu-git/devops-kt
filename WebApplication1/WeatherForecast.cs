using Npgsql;
using StackExchange.Redis;
using System.ComponentModel;
using System.Diagnostics.Metrics;
using System.Reflection.Metadata.Ecma335;
using System.Timers;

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
        public static Dictionary<string, int> Buruh = new Dictionary<string, int>();
        public string Name { get; set; }

        public int Price { get; set; }

        public string Author { get; set; }

        public string TextLink { get; set; }

        public int Vievs { get; set; }

        public Book(string name, int price, string author, string textLink, int views)
        {
            this.Name = name;
            this.Price = price;
            this.Author = author;
            this.TextLink = textLink;
            this.Vievs = views;
        }
        public static async Task GTAsync(NpgsqlDataSource db)
        {
            foreach (var item in Buruh.ToArray())
            {
                await using var cmd = db.CreateCommand(
                    "UPDATE books SET views = views + $1 WHERE id = $2");
                cmd.Parameters.AddWithValue(item.Value);
                cmd.Parameters.AddWithValue(item.Key);
                await cmd.ExecuteNonQueryAsync();
            }
        }
        public static async Task<List<Book>> GetBooksAsync(NpgsqlDataSource db, IConnectionMultiplexer redis, object? searchArg = null,string? searchType = null)
        {
            var cache = redis.GetDatabase();

            var rows = new List<(int Id, int Price, string Author, string Name, int views)>();
            string arg;
            switch (searchType) 
            {
                case "name":
                    arg = "SELECT id, price, author, name, views FROM books WHERE name = $1";
                    break;
                case "price":
                    arg = "SELECT id, price, author, name, views FROM books WHERE price = $1";
                    break;
                case "author":
                    arg = "SELECT id, price, author, name, views FROM books WHERE author = $1";
                    break;
                default:
                    arg = "SELECT id, price, author, name, views FROM books";
                    break;
            }
            await using var cmd = db.CreateCommand(arg);
                if (searchType != null)
                    cmd.Parameters.AddWithValue(searchArg.ToString());
            await using var reader = await cmd.ExecuteReaderAsync();
            {
                while (await reader.ReadAsync())
                {
                    rows.Add((
                        reader.GetInt32(reader.GetOrdinal("id")),
                        reader.GetInt32(reader.GetOrdinal("price")),
                        reader.GetString(reader.GetOrdinal("author")),
                        reader.GetString(reader.GetOrdinal("name")),
                        reader.GetInt32(reader.GetOrdinal("views"))
                    ));
                }
            }

            var books = new List<Book>();
            foreach (var row in rows)
            {
                var cacheKey = $"book:textLink:{row.Id}";
                var cachedName = await cache.StringGetAsync(cacheKey);

                string link;

                if (cachedName.HasValue)
                {
                    link = cachedName.ToString();
                }
                else
                {
                    await using var nameCmd = db.CreateCommand("SELECT textLink FROM books WHERE id = $1");
                    nameCmd.Parameters.AddWithValue(row.Id);

                    var result = await nameCmd.ExecuteScalarAsync();
                    if (result is not string dbLink)
                        continue;

                    link = dbLink;

                    await cache.StringSetAsync(
                        cacheKey,
                        link,
                        expiry: TimeSpan.FromMinutes(5));
                }
                if(books.Count == 1) 
                {
                    if (Buruh.ContainsKey(books[0].Name)) 
                    {
                        Buruh[books[0].Name] += 1;
                    }
                    else 
                    {
                        Buruh.Add(books[0].Name, 1);
                    }
                }

                books.Add(new Book(row.Name, row.Price, row.Author, link, row.views));
            }
            return books;

        }
    }
}

