"""Read-only inventory of non-expired GitHub Actions artifacts for this repository."""

from __future__ import annotations

from dataclasses import dataclass
import json
import os
from typing import Callable, Mapping
from urllib.error import HTTPError, URLError
from urllib.parse import quote, urlencode
from urllib.request import Request, urlopen

API_ROOT = "https://api.github.com"
API_VERSION = "2022-11-28"
PAGE_SIZE = 100
WARNING_THRESHOLD_BYTES = 400 * 1024 * 1024
MIB = 1024 * 1024


class InventoryError(RuntimeError):
    """The artifact inventory could not be collected completely."""


@dataclass(frozen=True)
class ArtifactInventory:
    active_bytes: int
    active_count: int
    expired_count: int


def _artifact_records(payload: object) -> list[dict[str, object]]:
    if not isinstance(payload, dict) or not isinstance(payload.get("artifacts"), list):
        raise InventoryError("GitHub API returned an invalid artifacts response")
    records = payload["artifacts"]
    if not all(isinstance(record, dict) for record in records):
        raise InventoryError("GitHub API returned an invalid artifact entry")
    return records


def _summarize(records: list[dict[str, object]]) -> ArtifactInventory:
    active_bytes = 0
    active_count = 0
    expired_count = 0
    for record in records:
        name = record.get("name")
        expired = record.get("expired")
        size = record.get("size_in_bytes")
        if not isinstance(name, str) or not isinstance(expired, bool):
            raise InventoryError("GitHub API returned an artifact without a valid name or expiry flag")
        if not isinstance(size, int) or isinstance(size, bool) or size < 0:
            raise InventoryError("GitHub API returned an artifact with an invalid size")
        if expired:
            expired_count += 1
        else:
            active_count += 1
            active_bytes += size
    return ArtifactInventory(active_bytes, active_count, expired_count)


def _request_page(
    repository: str,
    token: str,
    page: int,
    *,
    opener: Callable[..., object],
    page_size: int,
) -> list[dict[str, object]]:
    query = urlencode({"per_page": page_size, "page": page})
    url = f"{API_ROOT}/repos/{quote(repository, safe='/')}/actions/artifacts?{query}"
    request = Request(
        url,
        headers={
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {token}",
            "X-GitHub-Api-Version": API_VERSION,
        },
    )
    try:
        with opener(request, timeout=30) as response:
            payload = json.loads(response.read().decode("utf-8"))
    except HTTPError as error:
        raise InventoryError(f"GitHub artifact API returned HTTP {error.code}") from error
    except (URLError, TimeoutError, OSError) as error:
        raise InventoryError(f"GitHub artifact API request failed: {error.__class__.__name__}") from error
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise InventoryError("GitHub artifact API returned invalid JSON") from error
    return _artifact_records(payload)


def get_inventory(
    repository: str,
    token: str,
    *,
    opener: Callable[..., object] = urlopen,
    page_size: int = PAGE_SIZE,
) -> ArtifactInventory:
    if not repository or "/" not in repository:
        raise InventoryError("GITHUB_REPOSITORY must use owner/repository format")
    if not token:
        raise InventoryError("GITHUB_TOKEN is required to read Actions artifacts")
    if page_size < 1:
        raise ValueError("page_size must be positive")

    records: list[dict[str, object]] = []
    page = 1
    while True:
        current_page = _request_page(repository, token, page, opener=opener, page_size=page_size)
        records.extend(current_page)
        if len(current_page) < page_size:
            break
        page += 1
    return _summarize(records)


def report_lines(
    repository: str,
    inventory: ArtifactInventory,
    *,
    warning_threshold_bytes: int = WARNING_THRESHOLD_BYTES,
) -> list[str]:
    lines = [
        f"Actions artifact inventory for {repository}",
        f"Active artifacts: {inventory.active_count}; expired entries ignored: {inventory.expired_count}",
        f"Active storage: {inventory.active_bytes} bytes ({inventory.active_bytes / MIB:.2f} MiB)",
    ]
    if inventory.active_bytes >= warning_threshold_bytes:
        lines.append(
            "::warning title=Actions artifact storage::"
            f"Repository artifacts are at or above the warning threshold of "
            f"{warning_threshold_bytes / MIB:.0f} MiB."
        )
    return lines


def main(
    environ: Mapping[str, str] | None = None,
    *,
    opener: Callable[..., object] = urlopen,
    output: Callable[[str], object] = print,
) -> int:
    environment = os.environ if environ is None else environ
    repository = environment.get("GITHUB_REPOSITORY", "")
    token = environment.get("GITHUB_TOKEN", "")
    try:
        inventory = get_inventory(repository, token, opener=opener)
    except InventoryError as error:
        output(f"::error title=Actions artifact inventory::{error}")
        return 1
    for line in report_lines(repository, inventory):
        output(line)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
