# HTTP-контракты InvoiceFlow

Основание: [SPEC v0.2](../SPEC.md). В таблицах «Все роли» означает оператора, согласующего и администратора. Роли складываются. Во всех ответах даты счёта имеют формат `YYYY-MM-DD`, время событий — ISO 8601 UTC, ID — UUID, имена атрибутов — camelCase. UTC-даты фильтров задают включительную нижнюю и исключительную верхнюю границы. Отсутствие данных представляется `null`.

Новая загрузка создаёт счёт в `Uploaded` и ставит задание в очередь. Ранее созданные счета в `NeedsReview` сохраняются с `latestExtraction: null`. Этап 4 добавляет панель, экспорт, управление пользователями и рабочие экраны React.

## Общие правила

- Для JSON использовать `application/json`. Суммы, цена и количество в HTTP DTO передаются десятичными строками с точкой, без экспоненты, чтобы браузер сохранял точность. Например, `"118.00"`. Схема ответа AI ниже использует числа, которые сервер читает как `decimal`.
- `version` счёта и поставщика передаётся десятичной строкой без знака. Для PATCH и всех команд существующего счёта версия обязательна в JSON-теле. Отсутствие или неверный синтаксис даёт 400. Несовпадение возвращает `409 version_conflict` и `currentVersion` для доступного ресурса. Клиент перечитывает карточку перед повтором.
- PATCH использует объект с разрешёнными именами полей. Отсутствующие поля сохраняются, явный `null` очищает nullable-поле, пустой объект отклоняется. Для команд с обязательной версией объект только с `version` допустим, если команда не требует других полей. Массив `lines` целиком заменяет позиции, пустой массив очищает их. Неизвестные атрибуты отклоняются.
- Списки возвращают `{items, page, pageSize, totalCount}`. Страница начинается с 1, размер по умолчанию 25, максимум 100. Для выдачи за диапазон дат верхняя граница интерпретируется как исключительная.
- POST, PATCH и будущие изменяющие маршруты требуют заголовок `X-CSRF-TOKEN` вместе с antiforgery-cookie. Сначала получить токен, затем отправить логин, затем получить токен заново для сеанса. После выхода следующий запрос на вход также начинает с нового токена. Защищённые ответы с содержимым документа, сессиями и экспортом не кэшируются.
- Ошибка возвращается как `application/problem+json` с `type` (URI `urn:invoiceflow:problem:<code>`), `title`, `status`, `code` и `traceId`. Опциональные расширения: `errors` как массив `{path, code, message, severity}`, `existingInvoiceId` для дубля файла, `currentVersion` для конфликта версии и `candidateIds` для нерешённых дублей.

| HTTP | Коды и смысл |
|---|---|
| 400 | `invalid_request` для неверного JSON, формата, фильтра или обязательного параметра. `invalid_csrf` для отсутствующего или неверного antiforgery. |
| 401 | `authentication_required` для отсутствующего или недействительного сеанса, `invalid_credentials` для неудачного входа. |
| 403 | `forbidden` для отсутствующей роли, `self_approval_forbidden` для утверждения или возврата собственного счёта. |
| 404 | `not_found` для отсутствующих ресурсов и отсутствующих ID в партии экспорта. |
| 409 | `version_conflict`, `invalid_state`, `duplicate_file`, `duplicate_invoice`, `duplicates_unresolved`, `duplicate_candidate_stale`, `last_active_admin`, `email_in_use` или `invoice_not_approved`. |
| 413 / 415 | `file_too_large` или `unsupported_file_type`, включая сигнатуру, не соответствующую допустимому формату. |
| 422 | `invoice_validation_failed` для нарушений предметных правил, `file_unreadable` или `file_limit_exceeded` для повреждённого документа или лимита страниц/пикселей, `user_validation_failed` для недопустимых данных пользователя. |
| 429 / 503 | `rate_limited` с `Retry-After`, `file_unavailable` или `not_ready` для сбоя хранения или проверки БД. |

## Сеанс и готовность

| Маршрут | Доступ | Запрос и успешный ответ |
|---|---|---|
| `GET /api/auth/csrf` | Публичный | 200 `{requestToken, headerName}` и antiforgery-cookie. |
| `POST /api/auth/login` | Публичный + CSRF | `{email, password}` → 200 `{id, email, roles}` и cookie сеанса. Для неизвестного, деактивированного или неверного пароля одинаковый ответ. Ограничение частоты входа. |
| `GET /api/auth/me` | Все роли | 200 `{id, email, roles}`. |
| `POST /api/auth/logout` | Все роли | Пустое тело → 204 и удаление cookie сессии. |
| `GET /health` | Публичный | 200 `{"status":"healthy"}` после проверки БД, иначе 503 `not_ready`. В ответе нет деталей инфраструктуры. |

## Счета и оригиналы

`InvoiceSummary` содержит `id, supplierId, supplierName, invoiceNumber, invoiceDate, currency, grossAmount, status, uploadedAt, uploadedBy, version, hasBlockingIssues, hasUnresolvedDuplicates`. `InvoiceDetail` добавляет `dueDate, netAmount, taxAmount, lines, reconcileLineTotals, reconciliationComment, file, validationIssues, duplicateCandidates, latestExtraction, approvalHistory`.

- Позиция содержит nullable `description, quantity, unitPrice, discountAmount, netAmount, taxAmount`. Порядок соответствует массиву. `reconcileLineTotals` — boolean, значение по умолчанию false. Если строки введены и признак false, требуется `reconciliationComment` до отправки.
- `file` содержит `name, contentType, sizeBytes`. `validationIssues` — массив `{path, code, message, severity}` со значениями `error` и `warning`. Путь задаётся JSON Pointer. `duplicateCandidates` содержит `{id, otherInvoiceId, matchType, status, comment}`, где `matchType` равно `SupplierAndNumber` или `Likely`, `status` равно `Unresolved` или `Distinct`. Для точного блокирующего совпадения дополнительно возвращается `blocksSubmission`. Дубль файла обрабатывается на загрузке и в карточку не добавляется.
- `latestExtraction` принимает `null` или `{attemptCount, failureCode, finishedAt, suggestion, supplierSuggestions}`. `suggestion` — отдельный результат по [JSON Schema](extraction.schema.json) с числовыми значениями JSON. Сохранённые поля счёта меняются при PATCH. `supplierSuggestions` содержит до пяти `{id, name, matchType}`, где `matchType` равен `TaxId` или `Name`. Идентификатор поставщика подтверждает оператор. `approvalHistory` содержит `{decision, actorId, comment, occurredAt}`.
- `PATCH` принимает `version` и любое подмножество `supplierId, invoiceNumber, invoiceDate, dueDate, currency, netAmount, taxAmount, grossAmount, lines, reconcileLineTotals, reconciliationComment`. Nullable поля могут оставаться пустыми. Черновик с расхождением сумм сохраняется и возвращает найденные проблемы. Значения, которые невозможно сохранить без изменения точности либо нарушения диапазона или ссылки на поставщика, отклоняются с `422 invoice_validation_failed`.

| Маршрут | Доступ | Запрос и успешный ответ |
|---|---|---|
| `GET /api/invoices` | Все роли | `status, supplierId, number, invoiceDateFrom, invoiceDateTo, page, pageSize` → 200 страница `InvoiceSummary`. `number` — регистронезависимая подстрока. Сортировка по `uploadedAt` и ID по убыванию. |
| `POST /api/invoices` | Оператор | `multipart/form-data`, ровно одна часть `file`. 201 `InvoiceDetail` и `Location`. Дубль возвращает 409 с ID готовой записи. |
| `GET /api/invoices/{id}` | Все роли | 200 `InvoiceDetail`. |
| `GET /api/invoices/{id}/file` | Все роли | 200 байты оригинала, MIME из проверенных метаданных, заголовки длины, `nosniff` и безопасного имени. Параметр `download=true` задаёт attachment, по умолчанию браузер может показать оригинал. |
| `PATCH /api/invoices/{id}` | Оператор | Изменения и версия, только `NeedsReview` → 200 `InvoiceDetail` с новой версией. |
| `POST /api/invoices/{id}/retry` | Оператор | `{version}`, только `ExtractionFailed` → 202 `InvoiceDetail` в `Uploaded`. |
| `POST /api/invoices/{id}/manual-review` | Оператор | `{version}`, только `ExtractionFailed` → 200 `InvoiceDetail` в `NeedsReview`, оригинал и история на месте. |
| `POST /api/invoices/{id}/duplicates/{candidateId}/resolve` | Оператор | `{version, decision:"Distinct", comment}`, только действующий вероятный кандидат и `NeedsReview` → 200 `InvoiceDetail`. Комментарий после обрезки пробелов от 1 до 1000 символов. Устаревшее или точное совпадение даёт 409. |
| `POST /api/invoices/{id}/submit` | Оператор | `{version}`, только `NeedsReview` → 200 `InvoiceDetail` в `PendingApproval`. Нерешённые совпадения дают 409, ошибки полей или сумм 422. |
| `POST /api/invoices/{id}/approve` | Согласующий | `{version}`, только `PendingApproval` и чужой счёт → 200 `InvoiceDetail` в `Approved`. Сервер проверяет дубли и валидацию повторно. |
| `POST /api/invoices/{id}/return` | Согласующий | `{version, comment}`, только `PendingApproval` и чужой счёт → 200 `InvoiceDetail` в `NeedsReview`. Комментарий после обрезки от 1 до 1000 символов. |

Загрузка принимает до 20 МиБ на файл и до 21 МиБ на multipart-запрос. Формат определяется по байтам файла. PDF ограничен 20 страницами, JPEG и PNG — 25 млн пикселей. Для загрузки действует лимит 30 запросов в минуту на оператора. Оригинал поддерживает HTTP Range. PATCH принимает до 500 позиций. Номер счёта ограничен 200 символами, описание позиции и комментарий сверки — 1000 символами.

Пример запроса на правку черновика.

```json
{
  "version": "2",
  "supplierId": "95aca82b-f80c-4bb6-9ffe-605c1d8b68c0",
  "invoiceNumber": "INV-001",
  "invoiceDate": "2026-11-20",
  "currency": "ILS",
  "netAmount": "100.00",
  "taxAmount": "18.00",
  "grossAmount": "118.00",
  "lines": []
}
```

Если обе записи с одним поставщиком и номером пока на проверке, первое принятое действие submit занимает ключ. Для второй записи ответ будет `409 duplicate_invoice`. При появлении нового вероятного дубля между отправкой и утверждением approve возвращает `409 duplicates_unresolved`. Согласующий использует return, чтобы оператор рассмотрел кандидата.

## Поставщики, панель, экспорт и администрирование

`SupplierDto` содержит `id, name, country, taxId, email, phone, version`. Имя обязательно, остальные реквизиты nullable. `country` при наличии — двухбуквенный код, налоговый идентификатор хранится строкой. `UserDto` содержит `id, email, isActive, roles`. Роли доступны из закрытого списка `Operator`, `Approver` и `Administrator`. Email после создания учётной записи неизменяем в MVP.

| Маршрут | Доступ | Запрос и успешный ответ |
|---|---|---|
| `GET /api/suppliers` | Все роли | `q, page, pageSize`. Поиск по имени и налоговому ID → 200 страница `SupplierDto` по имени и ID. |
| `POST /api/suppliers` | Оператор | `{name, country?, taxId?, email?, phone?}` → 201 `SupplierDto`. |
| `PATCH /api/suppliers/{id}` | Оператор | `version` и подмножество полей создания → 200 `SupplierDto` с новой версией. |
| `GET /api/dashboard` | Все роли | `uploadedFrom, uploadedTo` в UTC, без фильтров последние 30 календарных дней с текущим днём → 200 `{total, byStatus, withBlockingIssues, withUnresolvedDuplicates}`. Счётчики включают только счета в периоде, статусы без счетов имеют значение 0. |
| `POST /api/exports` | Оператор или согласующий | `{format, invoiceIds}`. Формат `csv` или `xlsx`, от 1 до 500 уникальных ID. 200 файл с attachment и `X-Export-Batch-Id`. Возвращает `404 not_found` для отсутствующего ID и `409 invoice_not_approved` для неутверждённой записи. При любой ошибке партия не сохраняется. |
| `GET /api/admin/users` | Администратор | `q, isActive, page, pageSize` → 200 страница `UserDto` по email и ID. |
| `POST /api/admin/users` | Администратор | `{email, initialPassword, roles}`. Минимум одна роль для создаваемого активного пользователя. Пароль по правилам Identity, минимум 12 символов → 201 `UserDto`. Повтор email даёт 409. Пароль никогда не включается в ответ или аудит. |
| `PATCH /api/admin/users/{id}` | Администратор | `{isActive?, roles?}`. Переданные роли целиком заменяют прежние. Активная запись должна иметь хотя бы одну роль. 200 `UserDto`, попытка убрать последнего активного администратора даёт 409. Менять security stamp при изменении доступа. |
| `GET /api/audit` | Администратор | `from, to, actorId, entityType, entityId, page, pageSize` → 200 страница `{id, occurredAt, actorId, actorType, action, entityType, entityId, changes}` по времени и ID по убыванию. `changes` содержит разрешённые прежние и новые значения существенных полей. |

Экспорт возвращает `text/csv; charset=utf-8` или MIME XLSX. Колонки и форматы определены в §11 спецификации. Для CSV экранировать кавычки и защищать текстовые ячейки с формульно значимым началом, в том числе после ведущих пробелов. Для XLSX записывать пользовательские значения только в текстовые ячейки. Утверждённые данные счёта неизменяемы. Имя поставщика для экспорта берётся из снимка, сохранённого при утверждении.

Роль и активность меняются в одной транзакции. Изменение инвалидирует ранее выданные сеансы, поэтому следующий защищённый запрос возвращает `401 authentication_required`. Попытка убрать последнего активного администратора возвращает `409 last_active_admin`. Экспорт сохраняет состав и событие `InvoicesExported` до отправки файла.

## Извлечение

[JSON Schema Draft 2020-12](extraction.schema.json) является контрактом fake и внешнего адаптера. Все ключи в ответе обязательны, неизвестные поля и пропущенные ключи отклоняются. Неизвестные значения передаются как `null`, отсутствующие позиции — `[]`. `uncertainFields` содержит JSON Pointer на поле в ответе, например `/invoiceDate` или `/lines/0/unitPrice`. Схема проверяет структуру. Сервер дополнительно проверяет пути, парсит даты и числа, ограничивает размеры и проверяет предметные правила отдельно. Неизвестная валюта остаётся в предложении оператору и не переносится в подтверждённую валюту счёта.

Внешний адаптер передаёт схему в Strict Structured Outputs без аннотации `$schema`. Сервер проверяет ответ по полной схеме независимо от режима провайдера. Корректный неполный ответ ведёт в `NeedsReview`. Отказ, усечение и нарушение схемы получают разные коды `provider_refused`, `provider_incomplete` и `invalid_extraction_response`. Запросы провайдера не возвращают пользователю сырые сообщения или содержимое логов.

Состояния счёта при обработке — `Uploaded`, `Extracting`, затем `NeedsReview` или `ExtractionFailed`. Временный сбой оставляет счёт в `Extracting` до повторной попытки. После исчерпания последней аренды возвращается `lease_expired`. Успешный явный повтор отвечает 202 с `Location` карточки и новым счётчиком попыток. При ручном вводе сохраняется предыдущая запись извлечения. Аудит фоновых переходов содержит `actorType: "Service"` и `actorId: null`.
