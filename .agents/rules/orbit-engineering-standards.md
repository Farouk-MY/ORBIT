---
trigger: model_decision
description: "Apply when writing or reviewing ORBIT code, tests, build files or dependencies."
---

# Engineering standards

- C# / .NET 10 for shell, broker, core and workers; TypeScript + React for Mission Control, unless a decision changes this.
- Contracts between processes are versioned, schema-validated messages in one project.
- Enable nullable reference types and treat warnings as errors.
- Every requirement implemented names its ID in the test.
- Pin dependencies with lock files; check licence and maintenance before adding one.
- Providers sit behind interfaces with contract tests.
- Never block the audio thread; measure latency with timestamps at each stage.
- Verify with postconditions, not sleeps.
- Branch per task; small commits; never commit binaries of models or secrets.
