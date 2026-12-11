"""Translate transport failures at network boundaries, keeping file errors distinct."""
from http.client import HTTPException
from urllib.error import HTTPError


OFFLINE = "Нет подключения к интернету или сервер недоступен. Проверьте сеть и попробуйте снова."


def transfer(call, *args, **kwargs):
    try:
        return call(*args, **kwargs)
    except HTTPError as exc:
        if exc.code < 500:
            raise
        exc.close()
        raise ConnectionError(OFFLINE) from exc
    except (OSError, HTTPException) as exc:
        raise ConnectionError(OFFLINE) from exc
