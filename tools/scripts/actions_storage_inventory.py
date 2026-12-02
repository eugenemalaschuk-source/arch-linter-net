"""Read-only inventory of non-expired GitHub Actions artifacts for this repository."""

from __future__ import annotations

import argparse
from dataclasses import asdict, dataclass
from datetime import UTC, datetime
import json
import os
from typing import Callable, Mapping
from urllib.error import HTTPError, URLError
from urllib.parse import quote, urlencode, urlsplit, urlunsplit
from urllib.request import Request, urlopen

API_ROOT = "https://api.github.com"
API_VERSION = "2022-11-28"
PAGE_SIZE = 100
NOTICE_THRESHOLD_BYTES = 300 * 1024 * 1024
WARNING_THRESHOLD_BYTES = 400 * 1024 * 1024
MIB = 1024 * 1024
MAX_COMPLETE_SCANS = 3


class InventoryError(RuntimeError):
    """The artifact inventory could not be collected completely."""


class _IncompleteScanError(InventoryError):
    """A scan observed pagination drift and may succeed when collected again."""


@dataclass(frozen=True)
class ArtifactRecord:
    artifact_id: int
    name: str
    size_in_bytes: int
    expired: bool
    expires_at: str | None
    created_at: str | None
    workflow_run_id: int | None
    head_branch: str | None
    head_sha: str | None


@dataclass(frozen=True)
class ArtifactInventory:
    active_bytes: int
    active_count: int
    expired_count: int
    total_count: int
    artifacts: tuple[ArtifactRecord, ...]


def _optional_string(value: object, field: str) -> str | None:
    if value is not None and not isinstance(value, str):
        raise InventoryError(f"GitHub API returned an artifact with an invalid {field}")
    return value


def _artifact_records(payload: object) -> tuple[int, list[ArtifactRecord]]:
    if not isinstance(payload, dict) or not isinstance(payload.get("artifacts"), list):
        raise InventoryError("GitHub API returned an invalid artifacts response")
    total_count = payload.get("total_count")
    if not isinstance(total_count, int) or isinstance(total_count, bool) or total_count < 0:
        raise InventoryError("GitHub API returned an invalid total_count")

    records: list[ArtifactRecord] = []
    for raw_record in payload["artifacts"]:
        if not isinstance(raw_record, dict):
            raise InventoryError("GitHub API returned an invalid artifact entry")
        artifact_id = raw_record.get("id")
        name = raw_record.get("name")
        expired = raw_record.get("expired")
        size = raw_record.get("size_in_bytes")
        if not isinstance(artifact_id, int) or isinstance(artifact_id, bool) or artifact_id <= 0:
            raise InventoryError("GitHub API returned an artifact with an invalid ID")
        if not isinstance(name, str) or not name:
            raise InventoryError("GitHub API returned an artifact with an invalid name")
        if not isinstance(expired, bool):
            raise InventoryError("GitHub API returned an artifact with an invalid expiry flag")
        if not isinstance(size, int) or isinstance(size, bool) or size < 0:
            raise InventoryError("GitHub API returned an artifact with an invalid size")

        workflow_run = raw_record.get("workflow_run")
        if workflow_run is not None and not isinstance(workflow_run, dict):
            raise InventoryError("GitHub API returned an artifact with invalid producer metadata")
        workflow_run_id: int | None = None
        head_branch: str | None = None
        head_sha: str | None = None
        if isinstance(workflow_run, dict):
            run_id = workflow_run.get("id")
            if run_id is not None and (
                not isinstance(run_id, int) or isinstance(run_id, bool) or run_id <= 0
            ):
                raise InventoryError("GitHub API returned an artifact with an invalid producer run ID")
            workflow_run_id = run_id
            head_branch = _optional_string(workflow_run.get("head_branch"), "producer branch")
            head_sha = _optional_string(workflow_run.get("head_sha"), "producer head SHA")

        records.append(
            ArtifactRecord(
                artifact_id=artifact_id,
                name=name,
                size_in_bytes=size,
                expired=expired,
                expires_at=_optional_string(raw_record.get("expires_at"), "expiry timestamp"),
                created_at=_optional_string(raw_record.get("created_at"), "creation timestamp"),
                workflow_run_id=workflow_run_id,
                head_branch=head_branch,
                head_sha=head_sha,
            )
        )
    return total_count, records


def _link_parts(header: str) -> list[str]:
    """Split a Link header at commas outside angle-bracket URLs and quoted values."""
    parts: list[str] = []
    start = 0
    in_angle = False
    in_quote = False
    escaped = False
    for index, character in enumerate(header):
        if escaped:
            escaped = False
        elif character == "\\" and in_quote:
            escaped = True
        elif character == '"' and not in_angle:
            in_quote = not in_quote
        elif character == "<" and not in_quote:
            in_angle = True
        elif character == ">" and in_angle:
            in_angle = False
        elif character == "," and not in_angle and not in_quote:
            parts.append(header[start:index].strip())
            start = index + 1
    parts.append(header[start:].strip())
    return [part for part in parts if part]


def _next_link(header: str | None) -> str | None:
    if not header:
        return None
    next_urls: list[str] = []
    for part in _link_parts(header):
        target_end = part.find(">")
        if not part.startswith("<") or target_end < 0:
            continue
        target = part[1:target_end]
        parameters = part[target_end + 1 :].split(";")
        for parameter in parameters:
            key, separator, value = parameter.strip().partition("=")
            if separator and key.casefold() == "rel":
                relation = value.strip().strip('"')
                if "next" in relation.split():
                    next_urls.append(target)
    if len(set(next_urls)) > 1:
        raise InventoryError("GitHub artifact API returned multiple next-page links")
    return next_urls[0] if next_urls else None


def _response_header(response: object, name: str) -> str | None:
    headers = getattr(response, "headers", None)
    if headers is not None:
        value = headers.get(name)
        if value is not None:
            return str(value)
    getheader = getattr(response, "getheader", None)
    if callable(getheader):
        value = getheader(name)
        return str(value) if value is not None else None
    return None


def _request_page(
    url: str,
    repository: str,
    token: str,
    *,
    opener: Callable[..., object],
) -> tuple[int, list[ArtifactRecord], str | None]:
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
            next_url = _next_link(_response_header(response, "Link"))
    except HTTPError as error:
        raise InventoryError(f"GitHub artifact API returned HTTP {error.code}") from error
    except (URLError, TimeoutError, OSError) as error:
        raise InventoryError(f"GitHub artifact API request failed: {error.__class__.__name__}") from error
    except (UnicodeDecodeError, json.JSONDecodeError) as error:
        raise InventoryError("GitHub artifact API returned invalid JSON") from error
    total_count, records = _artifact_records(payload)
    if next_url is not None:
        expected = urlsplit(API_ROOT)
        parsed = urlsplit(next_url)
        expected_path = f"/repos/{quote(repository, safe='/')}/actions/artifacts"
        path_segments = parsed.path.strip("/").split("/")
        is_repository_id_alias = (
            len(path_segments) == 4
            and path_segments[0] == "repositories"
            and path_segments[1].isdigit()
            and path_segments[2:] == ["actions", "artifacts"]
        )
        if (
            parsed.scheme != expected.scheme
            or parsed.netloc != expected.netloc
            or (parsed.path != expected_path and not is_repository_id_alias)
            or parsed.username is not None
            or parsed.password is not None
            or parsed.fragment
        ):
            raise InventoryError("GitHub artifact API returned a next-page link outside this repository endpoint")
        # GitHub may emit a numeric repository alias in Link headers. Keep the
        # cursor from that link but request it through the caller's owner/name path.
        next_url = urlunsplit((expected.scheme, expected.netloc, expected_path, parsed.query, ""))
    return total_count, records, next_url


def _collect_complete_scan(
    repository: str,
    token: str,
    *,
    opener: Callable[..., object],
    page_size: int,
) -> tuple[int, tuple[ArtifactRecord, ...]]:
    query = urlencode({"per_page": page_size, "page": 1})
    current_url = f"{API_ROOT}/repos/{quote(repository, safe='/')}/actions/artifacts?{query}"
    visited_urls: set[str] = set()
    records_by_id: dict[int, ArtifactRecord] = {}
    expected_count: int | None = None

    while current_url is not None:
        if current_url in visited_urls:
            raise _IncompleteScanError("GitHub artifact API pagination repeated a page URL")
        visited_urls.add(current_url)
        total_count, page_records, next_url = _request_page(
            current_url,
            repository,
            token,
            opener=opener,
        )
        if expected_count is None:
            expected_count = total_count
        elif total_count != expected_count:
            raise _IncompleteScanError("GitHub artifact API total_count changed during pagination")

        for record in page_records:
            previous = records_by_id.get(record.artifact_id)
            if previous is not None and previous != record:
                raise _IncompleteScanError(
                    f"GitHub artifact API returned conflicting records for artifact ID {record.artifact_id}"
                )
            records_by_id[record.artifact_id] = record
        current_url = next_url

    if expected_count is None:
        raise _IncompleteScanError("GitHub artifact API did not return an inventory page")
    if len(records_by_id) != expected_count:
        raise _IncompleteScanError(
            f"GitHub artifact API returned {len(records_by_id)} unique artifacts but total_count was {expected_count}"
        )
    return expected_count, tuple(records_by_id[key] for key in sorted(records_by_id))


def _summarize(total_count: int, artifacts: tuple[ArtifactRecord, ...]) -> ArtifactInventory:
    active = [artifact for artifact in artifacts if not artifact.expired]
    expired_count = len(artifacts) - len(active)
    return ArtifactInventory(
        active_bytes=sum(artifact.size_in_bytes for artifact in active),
        active_count=len(active),
        expired_count=expired_count,
        total_count=total_count,
        artifacts=artifacts,
    )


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

    previous_snapshot: tuple[int, tuple[ArtifactRecord, ...]] | None = None
    last_incomplete_error: InventoryError | None = None
    for _ in range(MAX_COMPLETE_SCANS):
        try:
            current_snapshot = _collect_complete_scan(
                repository,
                token,
                opener=opener,
                page_size=page_size,
            )
        except _IncompleteScanError as error:
            previous_snapshot = None
            last_incomplete_error = error
            continue
        if current_snapshot == previous_snapshot:
            total_count, artifacts = current_snapshot
            return _summarize(total_count, artifacts)
        previous_snapshot = current_snapshot

    reason = f" Last pagination error: {last_incomplete_error}." if last_incomplete_error else ""
    raise InventoryError(
        f"Could not establish two consecutive identical complete artifact inventories within "
        f"{MAX_COMPLETE_SCANS} scans.{reason}"
    )


def report_lines(
    repository: str,
    inventory: ArtifactInventory,
    *,
    notice_threshold_bytes: int = NOTICE_THRESHOLD_BYTES,
    warning_threshold_bytes: int = WARNING_THRESHOLD_BYTES,
) -> list[str]:
    lines = [
        f"Actions artifact inventory for {repository}",
        f"Active artifacts: {inventory.active_count}; expired entries ignored: {inventory.expired_count}",
        f"Active storage: {inventory.active_bytes} bytes ({inventory.active_bytes / MIB:.2f} MiB)",
    ]
    if notice_threshold_bytes <= inventory.active_bytes < warning_threshold_bytes:
        lines.append(
            "::notice title=Actions artifact storage::"
            f"Repository artifacts reached the informational threshold of "
            f"{notice_threshold_bytes / MIB:.0f} MiB."
        )
    elif inventory.active_bytes >= warning_threshold_bytes:
        lines.append(
            "::warning title=Actions artifact storage::"
            f"Repository artifacts are at or above the warning threshold of "
            f"{warning_threshold_bytes / MIB:.0f} MiB."
        )
    return lines


def json_manifest(repository: str, inventory: ArtifactInventory) -> str:
    manifest = {
        "schema_version": 1,
        "generated_at": datetime.now(UTC).isoformat(),
        "repository": repository,
        "total_count": inventory.total_count,
        "active_count": inventory.active_count,
        "active_bytes": inventory.active_bytes,
        "expired_count": inventory.expired_count,
        "artifacts": [asdict(artifact) for artifact in inventory.artifacts],
    }
    return json.dumps(manifest, indent=2, sort_keys=True)


def main(
    environ: Mapping[str, str] | None = None,
    *,
    opener: Callable[..., object] = urlopen,
    output: Callable[[str], object] = print,
    json_output: bool = False,
) -> int:
    environment = os.environ if environ is None else environ
    repository = environment.get("GITHUB_REPOSITORY", "")
    token = environment.get("GITHUB_TOKEN", "")
    try:
        inventory = get_inventory(repository, token, opener=opener)
    except InventoryError as error:
        output(f"::error title=Actions artifact inventory::{error}")
        return 1
    if json_output:
        output(json_manifest(repository, inventory))
    else:
        for line in report_lines(repository, inventory):
            output(line)
    return 0


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--json", action="store_true", dest="json_output", help="write a validated ID-level manifest")
    arguments = parser.parse_args()
    raise SystemExit(main(json_output=arguments.json_output))
