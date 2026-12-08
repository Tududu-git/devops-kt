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

В ответе API вернёт созданную книгу вместе с автоматически назначенным `id`. Скопируй этот ID и подставь его вместо `123` в командах ниже:

```bash
BOOK_ID=123
```

### Получить книгу по ID

```bash
curl -i "http://localhost:8080/bookstore/books/$BOOK_ID"
```

### Найти по цене и названию

```bash
curl -i http://localhost:8080/bookstore/books/search/price/321
curl -i http://localhost:8080/bookstore/books/search/name/RedisTestBook
```

### Изменить книгу

Основной вариант — изменить книгу по ID:

```bash
curl -i -X PUT "http://localhost:8080/bookstore/books/change/id/$BOOK_ID" \
  -H 'Content-Type: application/json' \
  -d '{"name":"RedisTestBookUpdated","price":654,"author":"UpdatedAuthor","textLink":"https://example.com/updated"}'
```

Также можно изменить все книги с указанным старым названием:

```bash
curl -i -X PUT http://localhost:8080/bookstore/books/change/RedisTestBook \
  -H 'Content-Type: application/json' \
  -d '{"name":"RedisTestBookUpdated","price":654,"author":"UpdatedAuthor","textLink":"https://example.com/updated"}'
```

Если в базе есть несколько книг с названием `RedisTestBook`, этот запрос изменит их все.

### Получить все книги и найти по автору

```bash
curl -i http://localhost:8080/bookstore/books/all
curl -i http://localhost:8080/bookstore/books/search/author/UpdatedAuthor
```

### Удалить тестовую книгу

Удалить книгу по ID:

```bash
curl -i -X DELETE "http://localhost:8080/bookstore/books/delete/id/$BOOK_ID"
```

Также доступно удаление по названию. После изменения укажи новое название:

```bash
curl -i -X DELETE http://localhost:8080/bookstore/books/delete/RedisTestBookUpdated
```

