from __future__ import annotations

import json
from pathlib import Path
import re
import sys
from urllib.error import URLError
from urllib.parse import parse_qs, urlparse

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from actions_storage_inventory import (  # noqa: E402
    ArtifactInventory,
    InventoryError,
    NOTICE_THRESHOLD_BYTES,
    WARNING_THRESHOLD_BYTES,
    get_inventory,
    main,
    report_lines,
)


ROOT = Path(__file__).resolve().parents[3]
API_PAGE_2 = "https://api.github.com/repositories/1273180471/actions/artifacts?per_page=2&page=2"


def _artifact(
    artifact_id: int,
    name: str,
    size: int,
    *,
    expired: bool = False,
    run_id: int | None = 123,
    branch: str | None = "feature/storage",
    head_sha: str | None = "a" * 40,
) -> dict[str, object]:
    workflow_run = None
    if run_id is not None or branch is not None or head_sha is not None:
        workflow_run = {"id": run_id, "head_branch": branch, "head_sha": head_sha}
    return {
        "id": artifact_id,
        "name": name,
        "size_in_bytes": size,
        "expired": expired,
        "expires_at": "2026-12-03T10:00:00Z",
        "created_at": "2026-12-02T10:00:00Z",
        "workflow_run": workflow_run,
    }


class _Response:
    def __init__(self, value: object, *, headers: dict[str, str] | None = None) -> None:
        self._body = json.dumps(value).encode("utf-8")
        self.headers = headers or {}

    def __enter__(self) -> _Response:
        return self

    def __exit__(self, *args: object) -> None:
        return None

    def read(self) -> bytes:
        return self._body


def _one_page(payload: object) -> _Response:
    return _Response(payload)


def test_inventory_follows_link_header_deduplicates_ids_and_ignores_expired_artifacts() -> None:
    pages = {
        1: _Response(
            {
                "total_count": 3,
                "artifacts": [_artifact(1, "coverage-a", 4096), _artifact(2, "coverage-b", 2048)],
            },
            headers={"Link": f'<{API_PAGE_2}>; rel="next", <{API_PAGE_2}>; rel="last"'},
        ),
        2: _Response(
            {
                "total_count": 3,
                "artifacts": [
                    _artifact(2, "coverage-b", 2048),
                    _artifact(3, "expired", 9999, expired=True),
                ],
            }
        ),
    }
    requested_pages: list[int] = []

    def opener(request, *, timeout: int):
        assert timeout == 30
        assert urlparse(request.full_url).path == "/repos/owner/repository/actions/artifacts"
        page = int(parse_qs(urlparse(request.full_url).query)["page"][0])
        requested_pages.append(page)
        return pages[page]

    inventory = get_inventory("owner/repository", "token", opener=opener, page_size=2)

    assert inventory == ArtifactInventory(
        active_bytes=6144,
        active_count=2,
        expired_count=1,
        total_count=3,
        artifacts=inventory.artifacts,
    )
    assert [record.artifact_id for record in inventory.artifacts] == [1, 2, 3]
    assert requested_pages == [1, 2, 1, 2]


def test_inventory_retries_when_total_count_changes_between_pages() -> None:
    responses = [
        _Response(
            {"total_count": 2, "artifacts": [_artifact(1, "first", 1)]},
            headers={"Link": f'<{API_PAGE_2}>; rel="next"'},
        ),
        _Response({"total_count": 3, "artifacts": [_artifact(2, "second", 2)]}),
        _one_page({"total_count": 1, "artifacts": [_artifact(4, "stable", 4)]}),
        _one_page({"total_count": 1, "artifacts": [_artifact(4, "stable", 4)]}),
    ]
    calls = 0

    def opener(request, *, timeout: int):
        nonlocal calls
        response = responses[calls]
        calls += 1
        return response

    inventory = get_inventory("owner/repository", "token", opener=opener)

    assert inventory.active_bytes == 4
    assert [record.artifact_id for record in inventory.artifacts] == [4]
    assert calls == 4


def test_inventory_requires_two_consecutive_identical_complete_scans() -> None:
    responses = [
        _one_page({"total_count": 1, "artifacts": [_artifact(1, "first", 1)]}),
        _one_page({"total_count": 1, "artifacts": [_artifact(2, "second", 2)]}),
        _one_page({"total_count": 1, "artifacts": [_artifact(2, "second", 2)]}),
    ]
    calls = 0

    def opener(request, *, timeout: int):
        nonlocal calls
        response = responses[calls]
        calls += 1
        return response

    inventory = get_inventory("owner/repository", "token", opener=opener)

    assert inventory.active_bytes == 2
    assert calls == 3


def test_inventory_errors_when_three_complete_scans_never_match() -> None:
    calls = 0

    def opener(request, *, timeout: int):
        nonlocal calls
        calls += 1
        return _one_page({"total_count": 1, "artifacts": [_artifact(calls, f"run-{calls}", calls)]})

    with pytest.raises(InventoryError, match="two consecutive identical complete"):
        get_inventory("owner/repository", "token", opener=opener)

    assert calls == 3


def test_inventory_errors_after_three_incomplete_scans_without_partial_total() -> None:
    calls = 0

    def opener(request, *, timeout: int):
        nonlocal calls
        calls += 1
        return _one_page({"total_count": 2, "artifacts": [_artifact(1, "only-one", 1)]})

    with pytest.raises(InventoryError, match="unique artifacts but total_count was 2"):
        get_inventory("owner/repository", "token", opener=opener)

    assert calls == 3


@pytest.mark.parametrize(
    ("payload", "message"),
    [
        ({"total_count": "1", "artifacts": []}, "invalid total_count"),
        ({"total_count": 1, "artifacts": [_artifact(0, "bad-id", 1)]}, "invalid ID"),
    ],
)
def test_inventory_rejects_malformed_count_and_artifact_identity(payload: object, message: str) -> None:
    with pytest.raises(InventoryError, match=message):
        get_inventory("owner/repository", "token", opener=lambda request, *, timeout: _one_page(payload))


def test_inventory_rejects_next_link_outside_repository_api_endpoint() -> None:
    calls = 0

    def opener(request, *, timeout: int):
        nonlocal calls
        calls += 1
        return _Response(
            {"total_count": 2, "artifacts": [_artifact(1, "first", 1)]},
            headers={"Link": '<https://attacker.example/steal>; rel="next"'},
        )

    with pytest.raises(InventoryError, match="outside this repository endpoint"):
        get_inventory("owner/repository", "token", opener=opener)

    assert calls == 1


def test_thresholds_emit_notice_at_300_mib_and_warning_at_400_mib() -> None:
    notice = ArtifactInventory(NOTICE_THRESHOLD_BYTES, 1, 0, 1, ())
    warning = ArtifactInventory(WARNING_THRESHOLD_BYTES, 1, 0, 1, ())

    assert any(line.startswith("::notice ") for line in report_lines("owner/repository", notice))
    assert any(line.startswith("::warning ") for line in report_lines("owner/repository", warning))


def test_threshold_warning_does_not_fail_inventory() -> None:
    outputs: list[str] = []

    def opener(request, *, timeout: int):
        return _one_page(
            {"total_count": 1, "artifacts": [_artifact(1, "large", WARNING_THRESHOLD_BYTES)]}
        )

    result = main(
        {"GITHUB_REPOSITORY": "owner/repository", "GITHUB_TOKEN": "token"},
        opener=opener,
        output=outputs.append,
    )

    assert result == 0
    assert any(line.startswith("::warning ") for line in outputs)
    assert "419430400 bytes" in outputs[2]


def test_json_output_contains_id_and_producer_provenance_manifest() -> None:
    outputs: list[str] = []

    def opener(request, *, timeout: int):
        return _one_page({"total_count": 1, "artifacts": [_artifact(27, "architecture-health", 42)]})

    result = main(
        {"GITHUB_REPOSITORY": "owner/repository", "GITHUB_TOKEN": "token"},
        opener=opener,
        output=outputs.append,
        json_output=True,
    )

    assert result == 0
    assert len(outputs) == 1
    manifest = json.loads(outputs[0])
    assert manifest["repository"] == "owner/repository"
    assert manifest["total_count"] == 1
    assert manifest["artifacts"] == [
        {
            "artifact_id": 27,
            "name": "architecture-health",
            "size_in_bytes": 42,
            "expired": False,
            "expires_at": "2026-12-03T10:00:00Z",
            "created_at": "2026-12-02T10:00:00Z",
            "workflow_run_id": 123,
            "head_branch": "feature/storage",
            "head_sha": "a" * 40,
        }
    ]
    assert manifest["generated_at"]


def test_api_failure_is_visible_and_returns_failure_without_mutation() -> None:
    outputs: list[str] = []

    def opener(request, *, timeout: int):
        raise URLError("offline")

    result = main(
        {"GITHUB_REPOSITORY": "owner/repository", "GITHUB_TOKEN": "token"},
        opener=opener,
        output=outputs.append,
    )

    assert result == 1
    assert outputs == ["::error title=Actions artifact inventory::GitHub artifact API request failed: URLError"]


def test_inventory_workflow_is_scheduled_read_only_and_non_gating() -> None:
    workflow = (ROOT / ".github/workflows/actions-storage-inventory.yml").read_text(encoding="utf-8")

    assert 'cron: "17 */3 * * *"' in workflow
    assert "workflow_dispatch:" in workflow
    assert "pull_request:" not in workflow
    assert "actions: read" in workflow
    assert "contents: read" in workflow
    assert "actions: write" not in workflow
    assert "upload-artifact" not in workflow
    assert "DELETE" not in workflow
    assert "tools/scripts/actions_storage_inventory.py" in workflow


def test_ci_uses_long_retention_only_for_post_merge_badge_artifacts() -> None:
    workflow = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
    steps = re.split(r"(?m)(?=^      - name:)", workflow)
    uploads = [step for step in steps if "uses: actions/upload-artifact@" in step]
    retention_by_name: dict[str, int] = {}
    for step in uploads:
        artifact_name = re.search(r"(?m)^          name: (.+)$", step)
        retention = re.search(r"(?m)^          retention-days: (\d+)$", step)
        assert artifact_name is not None
        assert retention is not None
        retention_by_name[artifact_name.group(1)] = int(retention.group(1))

    assert len(uploads) == 16
    assert retention_by_name["architecture-health"] == 90
    assert retention_by_name["architecture-health-badge-v1"] == 90
    assert sum(value == 1 for value in retention_by_name.values()) == 14
    assert sum(value == 90 for value in retention_by_name.values()) == 2


@pytest.mark.parametrize("repository,token", [("", "token"), ("owner/repository", "")])
def test_inventory_rejects_missing_credentials(repository: str, token: str) -> None:
    with pytest.raises(InventoryError):
        get_inventory(repository, token)
