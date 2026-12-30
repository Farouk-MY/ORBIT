# ORBIT — Risk Register

S severity, L likelihood: C critical, H high, M medium, L low. Owner "Owner" means a decision is needed from you; "Dev" means you with Antigravity.

| ID | Risk | S | L | Mitigation | Trigger to re-plan | Owner |
|---|---|---|---|---|---|---|
| R-01 | Derja recognition too weak | H | H | Own test set, vocabulary biasing, confirmations, French/English pin | BM-V4 below gate | Owner |
| R-02 | Scope exceeds one developer | C | H | Gates, MVP discipline, reuse | A phase at 1.5× estimate | Owner |
| R-03 | OS vendors and labs ship the same features | H | H | Differentiate on proof, undo, skills, choice, Derja | Competitor covers ≥ 3 differentiators | Owner |
| R-04 | Spoken commands from others or media | H | M | No voice-only R3, call suppression, AEC | Any BM-X2 failure | Dev |
| R-05 | Prompt injection | C | M | Reader/Actor, scopes, approvals, egress list | Any unauthorized action | Dev |
| R-06 | False "Done" | H | H | Deterministic checkers, Unverified state | BM-T2 above 2% | Dev |
| R-07 | UI Automation coverage too thin | H | M | Coverage matrix, adapters, vision, honest scope | Priority apps fail P0-08 | Dev |
| R-08 | "Orbit" triggers falsely | M | H | Test "Hey Orbit", threshold, push-to-talk | PERF-13 fails | Owner |
| R-09 | Echo cancellation fails on speakers | H | M | Two AEC paths, headphone mode | Self-interruptions in test | Dev |
| R-10 | WPF capsule or C# learning slows progress | M | M | P0-06 spike, Tauri fallback | Spike misses quality or time box | Owner |
| R-11 | Cloud cost higher than expected | M | M | Caps, routing, idle session close, replay | 70% of monthly cap by mid-month | Owner |
| R-12 | Provider or price changes | M | H | Adapters, dated config, second provider | Deprecation notice | Dev |
| R-13 | Development agent makes unsafe or unreviewed changes | H | M | Request Review preset, deny rules, git, protected paths | Any change outside plan | Owner |
| R-14 | "Orbit" name cannot be used commercially | M | H | Codename only; clearance before release | Decision to publish | Owner |
| R-15 | Account ban from anti-cheat | H | L | No hooks, overlay or injection while gaming | — | Dev |
| R-16 | Privacy or legal issue with recordings | H | L | No raw retention, indicators, legal review before distribution | First external user | Owner |
| R-17 | Compromised dependency, model or MCP server | H | L | Pin, hash, allow-list, SBOM | Advisory | Dev |
| R-18 | Laptop no longer sleeps or drains battery | M | M | Release mic when idle; test | P0-14 fails | Dev |
| R-19 | Unsigned builds blocked or distrusted | M | H | OV certificate before release | Distribution | Owner |
| R-20 | Isolated second desktop never becomes usable | L | M | Design does not depend on it | — | Dev |
