---
trigger: always_on
description: "Non-negotiable ORBIT security and safety invariants"
---

# Security invariants

- Every side effect needs a Broker-issued capability token. No bypass path, not even in tests of product code.
- Approvals are bound to the exact action; changed parameters void them.
- Voice alone never approves send, delete, purchase, publish, push, install or security changes.
- The stop path must work with the core, model and network down.
- Physical user input revokes foreground control; never retake it automatically.
- ORBIT never runs elevated, never bypasses UAC, Defender, CAPTCHA or anti-cheat.
- No raw audio or screen retention by default; no cloud audio before wake.
- Broker, audit, stop, updater, permission rules, security tests and benchmark definitions change only with explicit owner approval.
