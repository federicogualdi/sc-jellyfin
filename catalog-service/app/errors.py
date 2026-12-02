class CatalogError(Exception):
    status = 500
    code = "internal_error"

    def __init__(self, message: str = ""):
        super().__init__(message or self.code)


class NotFound(CatalogError):
    status, code = 404, "not_found"


class UpstreamError(CatalogError):
    status, code = 502, "upstream_error"


class UpstreamTimeout(CatalogError):
    status, code = 504, "upstream_timeout"


class Unauthorized(CatalogError):
    status, code = 401, "unauthorized"
