from __future__ import annotations

from pathlib import Path

import yaml


_REPOSITORY_ROOT = Path(__file__).resolve().parents[3]
_RELEASE_WORKFLOW = _REPOSITORY_ROOT / ".github" / "workflows" / "release-nuget.yml"
_SETUP_DOTNET_ACTION = "actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73"


def test_nuget_publication_job_sets_up_the_locked_dotnet_sdk_before_push() -> None:
    workflow = yaml.safe_load(_RELEASE_WORKFLOW.read_text(encoding="utf-8"))
    steps = workflow["jobs"]["release"]["steps"]
    setup_index = next(
        index
        for index, step in enumerate(steps)
        if step.get("name") == "Set up locked .NET SDK for NuGet publication"
    )
    push_index = next(
        index
        for index, step in enumerate(steps)
        if step.get("name") == "Publish verified packages to NuGet.org"
    )
    setup_step = steps[setup_index]
    push_step = steps[push_index]

    assert setup_step["uses"] == _SETUP_DOTNET_ACTION
    assert setup_step["with"]["global-json-file"] == "global.json"
    assert setup_index < push_index
    assert "dotnet nuget push" in push_step["run"]
