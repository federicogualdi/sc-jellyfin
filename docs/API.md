# catalog-service API

Implemented in `catalog-service/app/main.py` (FastAPI; interactive docs at `/docs`).
`api_key` option, when set, is required on authenticated routes.

| Method | Path | Purpose |
|---|---|---|
| GET | `/health` | liveness (no auth) |
| GET | `/api/v1/categories` | list categories |
| GET | `/api/v1/categories/{category_id}/items` | items in a category |
| GET | `/api/v1/search?q=` | search |
| GET | `/api/v1/items/{item_id}/children` | seasons / episodes |
| GET | `/api/v1/items/{item_id}/stream` | resolve stream at play time |
| GET | `/domain` | current upstream domain state |
| POST | `/admin/domain` | change upstream domain |

Response models: `catalog-service/app/models.py`.
