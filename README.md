# WebApplication1

## Запуск

Из корневой папки репозитория запусти API, PostgreSQL и Redis:

```bash
cd WebApplication1
docker compose up --build
```

Оставь это окно работать. Команды проверки выполняй во втором терминале Ubuntu.

## Проверка API

Команды ниже используют `curl` и выполняются из папки `WebApplication1` во втором терминале. Они добавят тестовую книгу, проверят GET-запросы, изменят книгу и удалят её.

### Добавить книгу

```bash
curl -i -X POST http://localhost:8080/bookstore/books/add \
  -H 'Content-Type: application/json' \
  -d '{"name":"RedisTestBook","price":321,"author":"TestAuthor","textLink":"https://example.com/book"}'
```

### Найти по цене и названию

```bash
curl -i http://localhost:8080/bookstore/books/search/price/321
curl -i http://localhost:8080/bookstore/books/search/name/RedisTestBook
```

### Получить ID и изменить книгу

API не включает ID книги в ответ, поэтому для PUT-запроса получи его из PostgreSQL:

```bash
BOOK_ID=$(docker compose exec -T db psql -U postgres -d mydatabase -tA -c "SELECT id FROM books WHERE name = 'RedisTestBook' ORDER BY id DESC LIMIT 1;")
echo "ID книги: $BOOK_ID"
```

Измени книгу, подставив найденный ID:

```bash
curl -i -X PUT "http://localhost:8080/bookstore/books/change/$BOOK_ID" \
  -H 'Content-Type: application/json' \
  -d '{"name":"RedisTestBookUpdated","price":654,"author":"UpdatedAuthor","textLink":"https://example.com/updated"}'
```

### Получить все книги и найти по автору

```bash
curl -i http://localhost:8080/bookstore/books/all
curl -i http://localhost:8080/bookstore/books/search/author/UpdatedAuthor
```

### Удалить тестовую книгу

Маршрут удаления принимает название, поэтому после изменения укажи новое название:

```bash
curl -i -X DELETE http://localhost:8080/bookstore/books/delete/RedisTestBookUpdated
```

