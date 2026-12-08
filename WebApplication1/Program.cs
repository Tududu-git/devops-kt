using Npgsql;
using StackExchange.Redis;
using WebApplication1;
using static WebApplication1.Book;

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
builder.Services.AddHostedService<ViewsCheckSerivise>();

var app = builder.Build();

var dataSource = app.Services.GetRequiredService<NpgsqlDataSource>();
ViewsCheckSerivise.db = dataSource;

const string initSql = """
    CREATE TABLE IF NOT EXISTS books (
        id        SERIAL PRIMARY KEY,
        name      TEXT NOT NULL,
        price     INT  NOT NULL,
        author    TEXT NOT NULL,
        textLink  TEXT NOT NULL DEFAULT '',
        views     INT  NOT NULL DEFAULT 0
    );
    ALTER TABLE books ADD COLUMN IF NOT EXISTS textLink TEXT NOT NULL DEFAULT '';
    ALTER TABLE books ADD COLUMN IF NOT EXISTS views INT NOT NULL DEFAULT 0;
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

app.MapGet("/bookstore/books/all", async (NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        return Results.Ok(await Book.GetBooksAsync(db,redis));
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapGet("/bookstore/books/{id:int}", async (int id, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        var books = await Book.GetBooksAsync(db, redis, searchArg: id, searchType: "id");
        if (books.Count == 0)
            return Results.NotFound(new { message = $"книги с id {id} нет" });

        return Results.Ok(books[0]);
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});
 
 
app.MapGet("/bookstore/books/search/price/{price:int}", async (int price, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        return Results.Ok(await Book.GetBooksAsync(db, redis,searchArg:price,searchType:"price"));
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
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
        return Results.Problem(ex.Message);
    }
});
app.MapGet("/bookstore/books/search/name/{name}", async (string name, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    try
    {
        return Results.Ok(await Book.GetBooksAsync(db, redis, searchArg: name, searchType: "name"));
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});
app.MapPost("/bookstore/books/add", async (NewBook newBook, NpgsqlDataSource db) =>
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
            "INSERT INTO books (name, price, author, textLink) VALUES ($1, $2, $3, $4) RETURNING id");
        cmd.Parameters.AddWithValue(newBook.Name);
        cmd.Parameters.AddWithValue(newBook.Price);
        cmd.Parameters.AddWithValue(newBook.Author);
        cmd.Parameters.AddWithValue(newBook.TextLink);
        var id = (int)(await cmd.ExecuteScalarAsync())!;
        

        return Results.Created($"/bookstore/books/{id}", new Book(id,newBook.Name,newBook.Price,newBook.Author,newBook.TextLink,newBook.Views));
    }
    catch (Exception ex)
    {
        return Results.Problem(Convert.ToString(ex));
    }
});
app.MapDelete("/bookstore/books/delete/{name}", async (string name, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    var ids = new List<int>();
    await using (var cmd = db.CreateCommand("DELETE FROM books WHERE name = $1 RETURNING id"))
    {
        cmd.Parameters.AddWithValue(name);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            ids.Add(reader.GetInt32(reader.GetOrdinal("id")));
    }

    if (ids.Count == 0)
        return Results.NotFound(new { message = $"книги с названием {name} нету" });

    var cache = redis.GetDatabase();
    foreach (var id in ids)
        await cache.KeyDeleteAsync($"book:textLink:{id}");

    return Results.Ok(new { deleted = ids.Count });
});

app.MapDelete("/bookstore/books/delete/id/{id:int}", async (int id, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    await using var cmd = db.CreateCommand("DELETE FROM books WHERE id = $1");
    cmd.Parameters.AddWithValue(id);
    var affected = await cmd.ExecuteNonQueryAsync();

    if (affected == 0)
        return Results.NotFound(new { message = $"книги с id {id} нет" });

    await redis.GetDatabase().KeyDeleteAsync($"book:textLink:{id}");
    return Results.Ok(new { deleted = affected, id });
});

app.MapPut("/bookstore/books/change/id/{id:int}", async (int id, Book newBook, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
{
    var errors = new List<string>();
    if (string.IsNullOrWhiteSpace(newBook.Name)) errors.Add("название книги отсутствует");
    if (string.IsNullOrWhiteSpace(newBook.Author)) errors.Add("автор книги отсутствует");
    if (newBook.Price <= 0) errors.Add("цена 0 или отрицательная");
    if (string.IsNullOrWhiteSpace(newBook.TextLink)) errors.Add("ссылка отсутствует");

    if (errors.Count > 0)
        return Results.BadRequest(new { errors });

    await using var cmd = db.CreateCommand(
        "UPDATE books SET name = $1, price = $2, author = $3, textLink = $4 WHERE id = $5");
    cmd.Parameters.AddWithValue(newBook.Name);
    cmd.Parameters.AddWithValue(newBook.Price);
    cmd.Parameters.AddWithValue(newBook.Author);
    cmd.Parameters.AddWithValue(newBook.TextLink);
    cmd.Parameters.AddWithValue(id);

    var affected = await cmd.ExecuteNonQueryAsync();
    if (affected == 0)
        return Results.NotFound(new { message = $"книги с id {id} нет" });

    await redis.GetDatabase().StringSetAsync(
        $"book:textLink:{id}",
        newBook.TextLink,
        expiry: TimeSpan.FromMinutes(5));

    newBook.Id = id;
    return Results.Ok(newBook);
});
app.MapPut("/bookstore/books/change/{name}", async (Book newBook, string name, NpgsqlDataSource db, IConnectionMultiplexer redis) =>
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
        var ids = new List<int>();

        await using (var cmd = db.CreateCommand(
            "UPDATE books SET name = $1, price = $2, author = $3, textLink = $4 WHERE name = $5 RETURNING id"))
        {
            cmd.Parameters.AddWithValue(newBook.Name);
            cmd.Parameters.AddWithValue(newBook.Price);
            cmd.Parameters.AddWithValue(newBook.Author);
            cmd.Parameters.AddWithValue(newBook.TextLink);
            cmd.Parameters.AddWithValue(name);

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                ids.Add(reader.GetInt32(reader.GetOrdinal("id")));
        }

        if (ids.Count == 0)
            return Results.NotFound(new { message = $"книги с названием {name} нет" });

        var cache = redis.GetDatabase();
        foreach (var id in ids)
        {
            await cache.StringSetAsync(
                $"book:textLink:{id}",
                newBook.TextLink,
                expiry: TimeSpan.FromMinutes(5));
        }

        return Results.Ok(new
        {
            updated = ids.Count,
            ids,
            name = newBook.Name,
            newBook.Price,
            newBook.Author,
            newBook.TextLink
        });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});
app.Run();

