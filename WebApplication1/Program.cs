using Microsoft.AspNetCore.Mvc.Razor.Compilation;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using StackExchange.Redis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using WebApplication1;
using System.Timers;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default не задана");

builder.Services.AddNpgsqlDataSource(connectionString);

var redisConnection =
    builder.Configuration["Redis:ConnectionString"]
    ?? throw new InvalidOperationException("Redis:ConnectionString не задан");
builder.Services.AddSingleton<IConnectionMultiplexer>(
    _ => ConnectionMultiplexer.Connect(redisConnection));

ConnectionMultiplexer redis = await ConnectionMultiplexer.ConnectAsync("localhost:6379");

var app = builder.Build();

var dataSource = app.Services.GetRequiredService<NpgsqlDataSource>();

const string initSql = """
    CREATE TABLE IF NOT EXISTS books (
        id        SERIAL PRIMARY KEY,
        name      TEXT NOT NULL,
        price     INT  NOT NULL,
        author    TEXT NOT NULL,
        textLink  TEXT NOT NULL,
        views int default 0
    );
    """;

for (var attempt = 1; ; attempt++)
{
    try
    {
        await using var cmd = dataSource.CreateCommand(initSql);
        await cmd.ExecuteNonQueryAsync();
        break;
    }
    catch (NpgsqlException) when (attempt < 10)
    {
        app.Logger.LogWarning("БД ещё не готова, попытка {Attempt}/10", attempt);
        await Task.Delay(2000);
    }
}

var timer = new System.Timers.Timer(600000);
timer.Elapsed += async (sender, EventArgs) =>
{
    await Book.GTAsync(dataSource);
};
timer.Start();

app.MapGet("/bookstore/books/all", async (NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        return Results.Ok(await Book.GetBooksAsync(db,redis));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex);
    }
});
 
 
app.MapGet("/bookstore/books/search/price/{price}", async (int price, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        return Results.Ok(await Book.GetBooksAsync(db, redis,searchArg:price,searchType:"price"));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex);
    }
});
app.MapGet("/bookstore/books/search/author/{author}",async (string author, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        return Results.Ok(await Book.GetBooksAsync(db, redis,searchArg:author,searchType:"author"));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex);
    }
});
app.MapGet("/bookstore/books/search/name/{name}", async (string name, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        return Results.Ok(Book.GetBooksAsync(db, redis, searchArg: name, searchType: "name"));
    }
    catch (Exception ex)
    {
        return Results.BadRequest(ex);
    }
});
app.MapPost("/bookstore/books/add", async (Book newBook, NpgsqlDataSource db) =>
{
    var errors = new List<string>();
    if (string.IsNullOrWhiteSpace(newBook.Name))
        errors.Add("название книги отсутствует");
    if (string.IsNullOrWhiteSpace(newBook.Author))
        errors.Add("автор книги отсутствует");
    if (newBook.Price <= 0)
        errors.Add("цена 0 или отрицательная");
    if (string.IsNullOrWhiteSpace(newBook.TextLink))
        errors.Add("ссылка отсутствует");

    if (errors.Count > 0)
        return Results.BadRequest(new { errors });

    try
    {
        await using var cmd = db.CreateCommand(
            "INSERT INTO books (name, price, author, textLink) VALUES ($1, $2, $3, $4)");
        cmd.Parameters.AddWithValue(newBook.Name);
        cmd.Parameters.AddWithValue(newBook.Price);
        cmd.Parameters.AddWithValue(newBook.Author);
        cmd.Parameters.AddWithValue(newBook.TextLink);
        await cmd.ExecuteNonQueryAsync();

        return Results.Created($"/bookstore/books/search/name/{newBook.Name}", newBook);
    }
    catch (Exception ex)
    {
        return Results.Problem(Convert.ToString(ex));
    }
});
app.MapDelete("/bookstore/books/delete/{name}", async (string name, NpgsqlDataSource db) =>
{
    await using var cmd = db.CreateCommand("DELETE FROM books WHERE name = $1");
    cmd.Parameters.AddWithValue(name);
    int affected = await cmd.ExecuteNonQueryAsync();
    if (affected == 0)
        return Results.NotFound(new { message = $"книги с названием {name} нету" });
    return Results.Ok(new { deleted = affected });
});
app.MapPut("/bookstore/books/change/{ID}", async (Book newBook, int ID, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
var errors = new List<string>();
if (string.IsNullOrWhiteSpace(newBook.Name))
    errors.Add("название книги отсутствует");
if (string.IsNullOrWhiteSpace(newBook.Author))
    errors.Add("автор книги отсутствует");
if (newBook.Price <= 0)
    errors.Add("цена 0 или отрицательная");
if (string.IsNullOrWhiteSpace(newBook.TextLink))
    errors.Add("ссылка дерьмо");

if (errors.Count > 0)
    return Results.BadRequest(new { errors });
try
{
        var cache = redis.GetDatabase();
        var cacheKey = $"book:textLink:{ID}";
        await using var cmd = db.CreateCommand("UPDATE Books SET name = $1, price = $2, author = $3, textLink = $4 WHERE id = $5;");
    cmd.Parameters.AddWithValue(newBook.Name);
    cmd.Parameters.AddWithValue(newBook.Price);
    cmd.Parameters.AddWithValue(newBook.Author);
    cmd.Parameters.AddWithValue(newBook.TextLink);
    cmd.Parameters.AddWithValue(ID);
    int affected = await cmd.ExecuteNonQueryAsync();
    await cache.StringSetAsync(cacheKey, newBook.TextLink,expiry:TimeSpan.FromMinutes(5));
    if (affected == 0)
        return Results.NotFound(new { message = $"книги с id {ID} нету" });
    return Results.Ok(newBook);

    }
    catch (Exception ex) 
    {
        return Results.Problem(Convert.ToString(ex));
    }
});
app.Run();
