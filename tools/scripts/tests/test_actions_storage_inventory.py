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
    WARNING_THRESHOLD_BYTES,
    get_inventory,
    main,
)


ROOT = Path(__file__).resolve().parents[3]


def _artifact(name: str, size: int, *, expired: bool = False) -> dict[str, object]:
    return {"name": name, "size_in_bytes": size, "expired": expired}


class _Response:
    def __init__(self, value: object) -> None:
        self._body = json.dumps(value).encode("utf-8")

    def __enter__(self) -> _Response:
        return self

    def __exit__(self, *args: object) -> None:
        return None

    def read(self) -> bytes:
        return self._body


def test_inventory_paginates_and_ignores_expired_artifacts() -> None:
    pages = {
        1: {"artifacts": [_artifact("coverage-a", 4096), _artifact("expired", 9999, expired=True)]},
        2: {"artifacts": [_artifact("coverage-b", 2048)]},
    }
    requested_pages: list[int] = []

    def opener(request, *, timeout: int):
        assert timeout == 30
        page = int(parse_qs(urlparse(request.full_url).query)["page"][0])
        requested_pages.append(page)
        return _Response(pages[page])

    inventory = get_inventory("owner/repository", "token", opener=opener, page_size=2)

    assert inventory == ArtifactInventory(active_bytes=6144, active_count=2, expired_count=1)
    assert requested_pages == [1, 2]


def test_threshold_emits_warning_without_failing_inventory() -> None:
    outputs: list[str] = []

    def opener(request, *, timeout: int):
        return _Response({"artifacts": [_artifact("large", WARNING_THRESHOLD_BYTES)]})

    result = main(
        {"GITHUB_REPOSITORY": "owner/repository", "GITHUB_TOKEN": "token"},
        opener=opener,
        output=outputs.append,
    )

    assert result == 0
    assert any(line.startswith("::warning ") for line in outputs)
    assert "419430400 bytes" in outputs[2]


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

    assert "schedule:" in workflow
    assert "workflow_dispatch:" in workflow
    assert "pull_request:" not in workflow
    assert "actions: read" in workflow
    assert "contents: read" in workflow
    assert "actions: write" not in workflow
    assert "upload-artifact" not in workflow
    assert "DELETE" not in workflow
    assert "tools/scripts/actions_storage_inventory.py" in workflow


def test_ci_transient_artifact_uploads_use_one_day_retention() -> None:
    workflow = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
    steps = re.findall(r"(?ms)^      - name:.*?(?=^      - name:|\Z)", workflow)
    uploads = [step for step in steps if "uses: actions/upload-artifact@" in step]

    assert len(uploads) == 16
    assert all("retention-days: 1" in step for step in uploads)


@pytest.mark.parametrize("repository,token", [("", "token"), ("owner/repository", "")])
def test_inventory_rejects_missing_credentials(repository: str, token: str) -> None:
    with pytest.raises(InventoryError):
        get_inventory(repository, token)
