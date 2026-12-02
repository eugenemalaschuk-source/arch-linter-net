# Spec Delta

## ADDED Requirements

### Requirement: Qodana evidence uses short exact-run retention

Qodana evidence artifacts SHALL be retained for two days and SHALL remain bound to their exact repository, pull request, head, and workflow attempt. Missing or expired evidence SHALL remain failed or unassessable; recovery SHALL rerun the Qodana scan for that pull request.

#### Scenario: Trusted publisher consumes fresh evidence

- **WHEN** a Qodana scan completes and its trusted publisher processes the run
- **THEN** the publisher validates only the named evidence from that exact workflow run and attempt
- **AND** the evidence remains available for two days after upload

#### Scenario: Qodana evidence expired before publication or retry

- **WHEN** the trusted publisher cannot retrieve the exact-run evidence because it is missing or expired
- **THEN** the required Qodana result remains failed or unassessable
- **AND** recovery reruns the Qodana scan and never substitutes evidence from another run
