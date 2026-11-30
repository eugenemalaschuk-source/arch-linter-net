from __future__ import annotations

import hashlib
import json
import subprocess
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

import _release_workspace  # noqa: E402
import create_release_scope_evidence as generator  # noqa: E402
from _release_workspace import _allowed_roots  # noqa: E402
from create_release_scope_evidence import (  # noqa: E402
    _issue_number,
    _read_declaration,
    _repository,
    _safe_path,
    _source_commit,
    build_evidence,
)

_COMMIT = "b" * 40
_REPOSITORY = "owner/arch-linter-net"


def _raise_different_drives(_: object) -> str:
    raise ValueError("different drives")


def _declaration(
    directory: Path,
    target: str = "0.6.4",
    *,
    name: str | None = None,
    declaration_id: str | None = None,
    story: int = 527,
    required: list[dict] | None = None,
    excluded: list[dict] | None = None,
    delivered: list[dict] | None = None,
) -> Path:
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / (name or f"scope-for-{target}.json")
    path.write_text(
        json.dumps(
            {
                "schema": "checkpoint-b-release-scope-declaration/v2",
                "declaration_id": declaration_id or f"v{target}-authority",
                "release_target": target,
                "story": story,
                "required_items": required
                if required is not None
                else [
                    {"issue": 525, "finding": "selector", "summary": "Select API surface"},
                    {"issue": 526, "finding": "gate", "summary": "Validate consumer exit"},
                ],
                "excluded_items": excluded
                if excluded is not None
                else [{"issue": 450, "reason": "Separate post-release refactoring."}],
                "delivered_items": delivered if delivered is not None else [],
            }
        ),
        encoding="utf-8",
    )
    return path


def _manifest(tmp_path: Path, version: str = "0.6.4", commit: str = _COMMIT) -> Path:
    path = tmp_path / "package-manifest.json"
    path.write_text(json.dumps({"version": version, "source_commit": commit}), encoding="utf-8")
    return path


def _stub_gh(
    monkeypatch,
    states: dict[int, str],
    returncode: int = 0,
    stderr: str = "",
) -> list[list[str]]:
    invocations: list[list[str]] = []

    def fake_run(argv, **kwargs):
        invocations.append(argv)
        number = int(argv[3])
        return subprocess.CompletedProcess(
            argv,
            returncode,
            stdout=json.dumps(
                {"number": number, "state": states.get(number, "CLOSED"), "title": f"Item {number}"}
            ),
            stderr=stderr,
        )

    monkeypatch.setattr(generator.subprocess, "run", fake_run)
    return invocations


def test_coexisting_release_targets_select_their_own_reviewed_authority(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    v064 = _declaration(scopes, declaration_id="v0.6.4-public-api-consumer-exit")
    v070 = _declaration(
        scopes,
        "0.7.0",
        declaration_id="v0.7.0-release-architecture-forensics",
        story=613,
        required=[{"issue": 614, "finding": "scope", "summary": "Versioned release authority"}],
        excluded=[{"issue": 287, "reason": "Manual trust work is non-blocking."}],
        delivered=[{"issue": 222, "reason": "Delivered release context."}],
    )
    _stub_gh(monkeypatch, {})

    maintenance = build_evidence(scopes, _manifest(tmp_path), _COMMIT, _REPOSITORY)
    current = build_evidence(scopes, _manifest(tmp_path, "0.7.0"), _COMMIT, _REPOSITORY)

    assert maintenance["declaration_id"] == "v0.6.4-public-api-consumer-exit"
    assert maintenance["story"] == 527
    assert maintenance["declaration_sha256"] == hashlib.sha256(v064.read_bytes()).hexdigest()
    assert current["declaration_id"] == "v0.7.0-release-architecture-forensics"
    assert current["story"] == 613
    assert current["declaration_sha256"] == hashlib.sha256(v070.read_bytes()).hexdigest()
    assert current["excluded_items"] == [{"issue": 287, "reason": "Manual trust work is non-blocking."}]
    assert current["delivered_items"] == [{"issue": 222, "reason": "Delivered release context."}]


def test_evidence_binds_required_states_to_the_candidate_not_exclusions(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes)
    manifest_path = _manifest(tmp_path)
    invocations = _stub_gh(monkeypatch, {525: "CLOSED", 526: "OPEN", 450: "OPEN"})

    evidence = build_evidence(scopes, manifest_path, _COMMIT, _REPOSITORY)

    assert evidence["schema"] == "checkpoint-b-release-scope/v2"
    assert evidence["candidate_version"] == "0.6.4"
    assert evidence["release_target"] == "0.6.4"
    assert evidence["source_commit"] == _COMMIT
    assert evidence["repository"] == _REPOSITORY
    assert evidence["candidate_manifest_sha256"] == hashlib.sha256(manifest_path.read_bytes()).hexdigest()
    assert [(item["issue"], item["state"]) for item in evidence["required_items"]] == [
        (525, "closed"),
        (526, "open"),
    ]
    assert evidence["excluded_items"] == [{"issue": 450, "reason": "Separate post-release refactoring."}]
    assert [int(argv[3]) for argv in invocations] == [525, 526]


def test_build_evidence_rejects_a_manifest_from_another_commit(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes)
    _stub_gh(monkeypatch, {})

    manifest = _manifest(tmp_path, commit="c" * 40)
    with pytest.raises(ValueError, match="source commit does not match"):
        build_evidence(scopes, manifest, _COMMIT, _REPOSITORY)


@pytest.mark.parametrize("version", ["0.6.5", "0.7.1", "0.9.0-preview.2"])
def test_unmapped_candidate_target_fails_closed(
    tmp_path: Path, monkeypatch, version: str
) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes, name="not-semantic.json")
    _stub_gh(monkeypatch, {})

    manifest = _manifest(tmp_path, version)
    with pytest.raises(ValueError, match="No reviewed release-scope declaration"):
        build_evidence(scopes, manifest, _COMMIT, _REPOSITORY)


def test_exact_preview_target_selects_reviewed_authority_without_authorizing_stable(
    tmp_path: Path, monkeypatch
) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    preview = _declaration(
        scopes,
        "0.9.0-preview.1",
        declaration_id="v0.9.0-preview.1-performance-dogfood",
        story=1000,
        required=[
            {"issue": 493, "finding": "prepared-analysis-evidence", "summary": "Measure repeated preparation"},
            {"issue": 502, "finding": "large-solution-benchmark", "summary": "Establish benchmark foundation"},
        ],
        excluded=[{"issue": 787, "reason": "Stable v0.9.0 release authority remains open."}],
        delivered=[],
    )
    _stub_gh(monkeypatch, {493: "CLOSED", 502: "CLOSED"})

    evidence = build_evidence(
        scopes,
        _manifest(tmp_path, "0.9.0-preview.1"),
        _COMMIT,
        _REPOSITORY,
    )

    assert evidence["candidate_version"] == "0.9.0-preview.1"
    assert evidence["release_target"] == "0.9.0-preview.1"
    assert evidence["story"] == 1000
    assert evidence["declaration_sha256"] == hashlib.sha256(preview.read_bytes()).hexdigest()
    assert [item["state"] for item in evidence["required_items"]] == ["closed", "closed"]

    stable_manifest = _manifest(tmp_path, "0.9.0")
    with pytest.raises(ValueError, match="No reviewed release-scope declaration matches candidate target 0.9.0"):
        build_evidence(scopes, stable_manifest, _COMMIT, _REPOSITORY)


def test_unsupported_prerelease_shape_fails_closed(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes)
    _stub_gh(monkeypatch, {})

    unsupported_manifest = _manifest(tmp_path, "0.9.0-rc.1")
    with pytest.raises(ValueError, match="exact stable or preview release target"):
        build_evidence(scopes, unsupported_manifest, _COMMIT, _REPOSITORY)


def test_prepublication_candidate_is_bound_without_selecting_stable_release_authority(
    tmp_path: Path, monkeypatch
) -> None:
    monkeypatch.chdir(tmp_path)
    manifest = _manifest(tmp_path, "0.8.0-acceptance.923")

    def unexpected_issue_lookup(*_args, **_kwargs):
        raise AssertionError("A pre-publication candidate must not resolve stable release-scope issues.")

    monkeypatch.setattr(generator.subprocess, "run", unexpected_issue_lookup)

    evidence = build_evidence(tmp_path / "missing-scopes", manifest, _COMMIT, _REPOSITORY, "prepublication")

    assert evidence == {
        "schema": "checkpoint-b-prepublication-authorization/v1",
        "candidate_version": "0.8.0-acceptance.923",
        "repository": _REPOSITORY,
        "source_commit": _COMMIT,
        "candidate_manifest_sha256": hashlib.sha256(manifest.read_bytes()).hexdigest(),
        "publication_authorized": False,
    }


def test_filename_cannot_redirect_target_selection(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes, "0.6.4", name="0.7.0.json")
    _stub_gh(monkeypatch, {})

    manifest = _manifest(tmp_path, "0.7.0")
    with pytest.raises(ValueError, match="No reviewed release-scope declaration matches candidate target 0.7.0"):
        build_evidence(scopes, manifest, _COMMIT, _REPOSITORY)


def test_duplicate_declarations_for_one_target_fail_closed(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes, name="first.json")
    _declaration(scopes, name="second.json")
    _stub_gh(monkeypatch, {})

    manifest = _manifest(tmp_path)
    with pytest.raises(ValueError, match="Multiple release-scope declarations"):
        build_evidence(scopes, manifest, _COMMIT, _REPOSITORY)


def test_unresolvable_required_issue_is_fatal(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes)
    _stub_gh(monkeypatch, {}, returncode=1, stderr="not found")

    manifest = _manifest(tmp_path)
    with pytest.raises(ValueError, match="Cannot resolve issue #525"):
        build_evidence(scopes, manifest, _COMMIT, _REPOSITORY)


def test_merged_pull_request_is_resolved_as_closed(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    _stub_gh(monkeypatch, {525: "MERGED"})

    states = generator._resolve_states(_REPOSITORY, [525])

    assert states[525]["state"] == "closed"


def test_malformed_required_issue_response_is_fatal(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes)

    def fake_run(argv, **kwargs):
        return subprocess.CompletedProcess(argv, 0, stdout="{}", stderr="")

    monkeypatch.setattr(generator.subprocess, "run", fake_run)

    manifest = _manifest(tmp_path)
    with pytest.raises(ValueError, match="Cannot resolve issue #525: invalid GitHub response"):
        build_evidence(scopes, manifest, _COMMIT, _REPOSITORY)


@pytest.mark.parametrize(
    ("declaration", "message"),
    [
        ({"schema": "other/v1"}, "not a release-scope declaration"),
        (
            {
                "schema": "checkpoint-b-release-scope-declaration/v2",
                "declaration_id": "v0.6.4-authority",
                "release_target": "0.6.4",
                "story": 527,
                "required_items": [],
                "excluded_items": [],
                "delivered_items": [],
            },
            "no required items",
        ),
        (
            {
                "schema": "checkpoint-b-release-scope-declaration/v2",
                "declaration_id": "v0.6.4-authority",
                "release_target": "0.6.4",
                "story": 527,
                "required_items": [{"issue": 525}, {"issue": 525}],
                "excluded_items": [],
                "delivered_items": [],
            },
            "duplicate required items",
        ),
        (
            {
                "schema": "checkpoint-b-release-scope-declaration/v2",
                "declaration_id": "v0.6.4-authority",
                "release_target": "0.6.4",
                "story": 527,
                "required_items": [{"issue": 525}],
                "excluded_items": [{"issue": 525, "reason": "Duplicated."}],
                "delivered_items": [],
            },
            "repeats an item",
        ),
        (
            {
                "schema": "checkpoint-b-release-scope-declaration/v2",
                "declaration_id": "invalid identity",
                "release_target": "0.6.4",
                "story": 527,
                "required_items": [{"issue": 525}],
                "excluded_items": [],
                "delivered_items": [],
            },
            "invalid declaration identity",
        ),
    ],
)
def test_malformed_declaration_is_rejected(tmp_path: Path, declaration: dict, message: str) -> None:
    path = tmp_path / "scope.json"
    path.write_text(json.dumps(declaration), encoding="utf-8")

    with pytest.raises(ValueError, match=message):
        _read_declaration(path)


@pytest.mark.parametrize("value", ["owner", "owner/name/extra", "owner/na me", "own;er/name", "", "-"])
def test_invalid_repository_is_rejected(value: str) -> None:
    with pytest.raises(ValueError, match="not a valid GitHub owner/name repository"):
        _repository(value)


@pytest.mark.parametrize("value", ["owner/name", "Owner/arch-linter-net", "o.w_n-er/a.b_c-d"])
def test_valid_repository_is_accepted(value: str) -> None:
    assert _repository(value) == value


@pytest.mark.parametrize("value", ["", "zzzzzzz", "12345", "b" * 65, "abc123; rm -rf /"])
def test_invalid_source_commit_is_rejected(value: str) -> None:
    with pytest.raises(ValueError, match="not a valid commit SHA"):
        _source_commit(value)


@pytest.mark.parametrize("value", [0, -1, "525", None, True, 4.0])
def test_invalid_issue_number_is_rejected(value) -> None:
    with pytest.raises(ValueError, match="not a valid issue number"):
        _issue_number(value)


def test_path_outside_the_workspace_is_rejected(tmp_path: Path, monkeypatch) -> None:
    workspace = tmp_path / "workspace"
    workspace.mkdir()
    monkeypatch.chdir(workspace)

    with pytest.raises(ValueError, match="resolves outside the release workspace"):
        _safe_path(Path("/etc/passwd"), "candidate manifest")


def test_traversal_out_of_the_workspace_is_rejected(tmp_path: Path, monkeypatch) -> None:
    workspace = tmp_path / "workspace"
    workspace.mkdir()
    monkeypatch.chdir(workspace)

    with pytest.raises(ValueError, match="resolves outside the release workspace"):
        _safe_path(Path("../../escaped.json"), "output")


def test_path_inside_the_workspace_is_accepted(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)

    assert _safe_path(Path("nested/file.json"), "output") == (tmp_path / "nested" / "file.json").resolve()


def test_allowed_roots_ignore_untrusted_cwd_and_git_markers(tmp_path: Path, monkeypatch) -> None:
    repository_root = _release_workspace._repository_root()
    fake_workspace = tmp_path / "attacker-controlled-workspace"
    fake_workspace.mkdir()
    (fake_workspace / ".git").mkdir()
    monkeypatch.setattr(_release_workspace, "_allowed_roots", _allowed_roots)
    monkeypatch.chdir(fake_workspace)

    assert _allowed_roots() == (repository_root,)
    with pytest.raises(ValueError, match="resolves outside the release workspace"):
        _safe_path(fake_workspace / "outside.json", "candidate manifest")


def test_incomparable_root_is_treated_as_not_containing(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.setattr(
        _release_workspace.os.path,
        "commonpath",
        _raise_different_drives,
    )

    with pytest.raises(ValueError, match="resolves outside the release workspace"):
        _safe_path(tmp_path / "file.json", "output")


def test_main_writes_target_selected_inventory_to_the_fixed_location(tmp_path: Path, monkeypatch) -> None:
    monkeypatch.chdir(tmp_path)
    scopes = tmp_path / "scopes"
    _declaration(scopes)
    _stub_gh(monkeypatch, {525: "CLOSED", 526: "CLOSED"})
    output = tmp_path / "artifacts" / "checkpoint-b" / "candidate-authorization.json"
    monkeypatch.setattr(generator, "_declarations_directory", lambda: scopes)
    monkeypatch.setattr(generator, "_candidate_manifest_path", lambda: _manifest(tmp_path))
    monkeypatch.setattr(generator, "_output_path", lambda: output)
    monkeypatch.setattr(
        sys,
        "argv",
        [
            "create_release_scope_evidence.py",
            "--source-commit",
            _COMMIT,
            "--repository",
            _REPOSITORY,
            "--mode",
            "publication",
        ],
    )

    assert generator.main() == 0
    written = json.loads(output.read_text(encoding="utf-8"))
    assert written["candidate_version"] == "0.6.4"
    assert [item["state"] for item in written["required_items"]] == ["closed", "closed"]


def test_main_rejects_caller_controlled_scope_paths(monkeypatch) -> None:
    monkeypatch.setattr(
        sys,
        "argv",
        [
            "create_release_scope_evidence.py",
            "--source-commit",
            _COMMIT,
            "--repository",
            _REPOSITORY,
            "--mode",
            "publication",
            "--scope-dir",
            "../elsewhere",
        ],
    )

    with pytest.raises(SystemExit):
        generator.main()


def test_fixed_locations_stay_inside_the_release_workspace() -> None:
    root = generator._repository_root()

    assert generator._declarations_directory().is_relative_to(root)
    assert generator._candidate_manifest_path().is_relative_to(root)
    assert generator._output_path().is_relative_to(root)


def test_shipped_declarations_preserve_reviewed_release_authorities() -> None:
    declarations = [
        _read_declaration(path)
        for path in sorted(generator._declarations_directory().glob("*.json"))
    ]

    by_target = {declaration["release_target"]: declaration for declaration in declarations}
    assert len(declarations) == len(by_target)
    historical_targets = {
        "0.6.4", "0.7.0", "0.7.1", "0.7.2", "0.7.3", "0.7.4",
        "0.8.0", "0.8.1", "0.8.2", "0.9.0-preview.1", "0.9.0", "0.9.1",
        "0.10.0-preview.1", "0.10.0-preview.2", "0.10.0-preview.3", "0.10.0", "0.10.1",
    }
    assert historical_targets <= set(by_target)
    assert by_target["0.6.4"]["story"] == 527
    assert {item["issue"] for item in by_target["0.6.4"]["required_items"]} == {525, 526}
    assert by_target["0.7.0"]["story"] == 613
    assert {item["issue"] for item in by_target["0.7.0"]["required_items"]} == {116, 234, 267, 269, 614}
    assert by_target["0.7.0"]["excluded_items"] == [
        {
            "issue": 287,
            "reason": "OpenSSF Metal-series passing self-assessment is manual/external trust housekeeping and is non-blocking by #613 design.",
        }
    ]
    assert by_target["0.7.0"]["delivered_items"] == [
        {
            "issue": 222,
            "reason": "Architecture policy badge is completed release context and is not an open v0.7 publication blocker.",
        }
    ]
    assert by_target["0.7.1"]["story"] == 668
    assert {item["issue"] for item in by_target["0.7.1"]["required_items"]} == {665}
    assert by_target["0.7.1"]["excluded_items"] == []
    assert by_target["0.7.1"]["delivered_items"] == []
    assert by_target["0.7.2"]["story"] == 674
    assert {item["issue"] for item in by_target["0.7.2"]["required_items"]} == {670, 671}
    assert by_target["0.7.2"]["excluded_items"] == []
    assert by_target["0.7.2"]["delivered_items"] == []
    assert by_target["0.7.3"]["story"] == 688
    assert {item["issue"] for item in by_target["0.7.3"]["required_items"]} == {683}
    assert by_target["0.7.3"]["excluded_items"] == []
    assert by_target["0.7.3"]["delivered_items"] == []
    assert by_target["0.7.4"]["story"] == 702
    assert {item["issue"] for item in by_target["0.7.4"]["required_items"]} == {697}
    assert by_target["0.7.4"]["excluded_items"] == []
    assert by_target["0.7.4"]["delivered_items"] == [
        {
            "issue": 699,
            "reason": "Repository-agent release-preparation workflow delivered after v0.7.3; explicitly no product behavior, release-pipeline semantics, package bytes, public API or OpenSpec capability change.",
        }
    ]
    assert by_target["0.8.0"]["story"] == 90
    assert {item["issue"] for item in by_target["0.8.0"]["required_items"]} == {
        504, 91, 92, 93, 95, 633, 672, 684, 706,
    }
    assert by_target["0.8.0"]["excluded_items"] == [
        {
            "issue": 510,
            "reason": "Optional diagram interoperability adapter; native declared topology is already complete without it.",
        },
        {
            "issue": 673,
            "reason": "Optional human-output readability improvement for policy check; no product-governance semantic dependency.",
        },
    ]
    assert by_target["0.8.0"]["delivered_items"] == [
        {
            "issue": 742,
            "reason": "Repository self-governance debt freeze; protects implementation debt but is not a user-facing v0.8 release capability.",
        }
    ]

    patch = by_target["0.8.1"]
    assert patch["declaration_id"] == "v0.8.1-stabilization-experimental-relay"
    assert patch["story"] == 806
    required = {item["issue"] for item in patch["required_items"]}
    assert required == {772, 784, 788, 800, 801, 849, 797, 835, 876, 913, 963, 971, 973}
    assert {item["issue"] for item in patch["excluded_items"]} == {922, 834, 836, 825, 650, 787}
    assert {item["issue"] for item in patch["delivered_items"]} == {
        783, 785, 826, 827, 828, 830, 831, 832, 833, 864, 872,
    }
    assert required.isdisjoint({806, 975, 976, 977, 825, 922, 834, 836})
    assert all("Owner: @eugenemalaschuk-source." in item["reason"] for item in patch["excluded_items"])
    assert "does not subtract bytes" in " ".join(patch["_comment"])

    hotfix = by_target["0.8.2"]
    assert hotfix["declaration_id"] == "v0.8.2-temporal-badge-publication-correctness"
    assert hotfix["story"] == 806
    assert {item["issue"] for item in hotfix["required_items"]} == {979, 982}
    assert {item["issue"] for item in hotfix["excluded_items"]} == {922, 834, 836, 825, 650, 787}
    assert hotfix["delivered_items"] == []
    assert all("Owner: @eugenemalaschuk-source." in item["reason"] for item in hotfix["excluded_items"])
    assert "Private Relay remains experimental / opt-in" in " ".join(hotfix["_comment"])

    preview = by_target["0.9.0-preview.1"]
    assert preview["declaration_id"] == "v0.9.0-preview.1-performance-dogfood"
    assert preview["story"] == 1000
    assert {item["issue"] for item in preview["required_items"]} == {493, 502, 655, 992}
    assert {item["issue"] for item in preview["excluded_items"]} == {
        19, 461, 492, 503, 650, 675, 787, 991, 998, 999,
    }
    assert preview["delivered_items"] == []
    assert "early-validation preview" in " ".join(preview["_comment"])
    assert "589.875" in " ".join(preview["_comment"])

    stable = by_target["0.9.0"]
    assert stable["declaration_id"] == "v0.9.0-stable-scope-cut"
    assert stable["story"] == 787
    assert {item["issue"] for item in stable["required_items"]} == {
        461, 493, 502, 503, 650, 655, 675, 849, 992, 998, 1030, 1034,
    }
    assert {item["issue"] for item in stable["excluded_items"]} == {
        492, 494, 495, 496, 497, 498, 499, 500, 501, 999, 1026, 1029,
    }
    assert {item["issue"] for item in stable["delivered_items"]} == {19, 991}
    assert "patch line" in " ".join(stable["_comment"])
    assert "reported as shipped" in " ".join(stable["_comment"])

    maintenance = by_target["0.9.1"]
    assert maintenance["declaration_id"] == "v0.9.1-immutable-release-asset-integrity"
    assert maintenance["story"] == 1042
    assert {item["issue"] for item in maintenance["required_items"]} == {1043}
    assert maintenance["excluded_items"] == []
    assert maintenance["delivered_items"] == []
    assert "published v0.9.0 GitHub Release" in " ".join(maintenance["_comment"])

    semantic_preview = by_target["0.10.0-preview.1"]
    assert semantic_preview["declaration_id"] == "v0.10.0-preview.1-semantic-annotations-and-metrics"
    assert semantic_preview["story"] == 565
    assert {item["issue"] for item in semantic_preview["required_items"]} == {566, 569, 1057}
    assert {item["issue"] for item in semantic_preview["excluded_items"]} == {
        567, 568, 570, 571, 572, 573, 574,
    }
    assert {item["issue"] for item in semantic_preview["delivered_items"]} == {1042}
    assert "does not claim that task or the v0.10.0 capability wave complete" in " ".join(
        semantic_preview["_comment"]
    )
    assert "version_override=0.10.0-preview.1" in " ".join(semantic_preview["_comment"])

    next_preview = by_target["0.10.0-preview.2"]
    assert next_preview["declaration_id"] == "v0.10.0-preview.2-health-audit-applicability"
    assert next_preview["story"] == 565
    assert {item["issue"] for item in next_preview["required_items"]} == {1061}
    assert {item["issue"] for item in next_preview["excluded_items"]} == {
        567, 568, 570, 571, 572, 573, 574,
    }
    assert {item["issue"] for item in next_preview["delivered_items"]} == {566, 569, 1057}
    assert "exactly 0.10.0-preview.2" in " ".join(next_preview["_comment"])
    assert "without version_override" in " ".join(next_preview["_comment"])

    stable_010 = by_target["0.10.0"]
    assert stable_010["declaration_id"] == "v0.10.0-stable-semantic-annotations"
    assert stable_010["story"] == 565
    assert {item["issue"] for item in stable_010["required_items"]} == {
        567, 568, 571, 573, 574, 1100,
    }

    maintenance_010 = by_target["0.10.1"]
    assert maintenance_010["declaration_id"] == "v0.10.1-health-and-source-evidence-stabilization"
    assert maintenance_010["story"] == 1120
    assert {item["issue"] for item in maintenance_010["required_items"]} == {
        1105, 1116, 1117, 1163, 1174,
    }
    assert maintenance_010["excluded_items"] == []
    assert {item["issue"] for item in maintenance_010["delivered_items"]} == {1112, 1119, 1121}
    maintenance_comment = " ".join(maintenance_010["_comment"])
    assert "corrective maintenance for the published v0.10.0 capability line" in maintenance_comment
    assert (
        "after #1177 and at 63affdf69eaec241ee6b4c9b04a66b7a51daade9 after scope PR #1178"
        in maintenance_comment
    )
    assert "after runner/scope PR #1179 and publication SDK fix PR #1180 are merged" in maintenance_comment
    assert "#1178, #1179, and #1180." in maintenance_comment
    assert "No unrelated next-minor capability is included." in maintenance_comment
    assert "without version_override" in maintenance_comment
    assert "The maintainer explicitly requested a normal publish=true patch workflow" in maintenance_comment
    assert "without a separate publish=false dry-run" in maintenance_comment
    assert "macos-14-arm64-us-default runner configuration was unsupported" in maintenance_comment
    assert "Run #109 from ced0d5cc8ed5d9dd273843546a34c13c380f85bd passed all 52 Checkpoint B shards" in (
        maintenance_comment
    )
    assert "failed before the first push because the publish job did not install SDK 10.0.402 from global.json" in (
        maintenance_comment
    )
    assert "Public package checks still return 404 for all five package IDs" in maintenance_comment


def test_shipped_patch_resolves_prerequisites_without_requiring_deferred_adoption(
    tmp_path: Path, monkeypatch
) -> None:
    monkeypatch.chdir(tmp_path)
    invocations = _stub_gh(monkeypatch, {825: "OPEN", 922: "OPEN", 834: "OPEN", 836: "OPEN"})
    manifest = _manifest(tmp_path, "0.8.1")

    evidence = build_evidence(generator._declarations_directory(), manifest, _COMMIT, _REPOSITORY)

    assert evidence["story"] == 806
    assert evidence["release_target"] == evidence["candidate_version"] == "0.8.1"
    assert evidence["source_commit"] == _COMMIT
    assert evidence["declaration_sha256"] == hashlib.sha256(
        (generator._declarations_directory() / "0.8.1.json").read_bytes()
    ).hexdigest()
    assert {int(argv[3]) for argv in invocations} == {
        772, 784, 788, 800, 801, 849, 797, 835, 876, 913, 963, 971, 973,
    }
    assert all(item["state"] == "closed" for item in evidence["required_items"])
    assert {item["issue"] for item in evidence["excluded_items"]} == {922, 834, 836, 825, 650, 787}


def test_shipped_v082_patch_requires_temporal_fix_and_merged_publisher_pins(
    tmp_path: Path, monkeypatch
) -> None:
    monkeypatch.chdir(tmp_path)
    invocations = _stub_gh(monkeypatch, {979: "CLOSED", 982: "CLOSED"})
    manifest = _manifest(tmp_path, "0.8.2")

    evidence = build_evidence(generator._declarations_directory(), manifest, _COMMIT, _REPOSITORY)

    assert evidence["story"] == 806
    assert evidence["release_target"] == evidence["candidate_version"] == "0.8.2"
    assert evidence["source_commit"] == _COMMIT
    assert evidence["declaration_sha256"] == hashlib.sha256(
        (generator._declarations_directory() / "0.8.2.json").read_bytes()
    ).hexdigest()
    assert {int(argv[3]) for argv in invocations} == {979, 982}
    assert [(item["issue"], item["state"]) for item in evidence["required_items"]] == [(979, "closed"), (982, "closed")]
    assert {item["issue"] for item in evidence["excluded_items"]} == {922, 834, 836, 825, 650, 787}


def test_shipped_v0101_patch_requires_current_maintenance_scope(
    tmp_path: Path, monkeypatch
) -> None:
    monkeypatch.chdir(tmp_path)
    invocations = _stub_gh(
        monkeypatch,
        {1105: "MERGED", 1116: "MERGED", 1117: "CLOSED", 1163: "CLOSED", 1174: "MERGED"},
    )
    manifest = _manifest(tmp_path, "0.10.1")

    evidence = build_evidence(generator._declarations_directory(), manifest, _COMMIT, _REPOSITORY)

    assert evidence["story"] == 1120
    assert evidence["release_target"] == evidence["candidate_version"] == "0.10.1"
    assert evidence["source_commit"] == _COMMIT
    assert evidence["declaration_sha256"] == hashlib.sha256(
        (generator._declarations_directory() / "0.10.1.json").read_bytes()
    ).hexdigest()
    assert [int(argv[3]) for argv in invocations] == [1105, 1116, 1117, 1163, 1174]
    assert [(item["issue"], item["state"]) for item in evidence["required_items"]] == [
        (1105, "closed"),
        (1116, "closed"),
        (1117, "closed"),
        (1163, "closed"),
        (1174, "closed"),
    ]
