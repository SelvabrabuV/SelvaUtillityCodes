# AI desktop control

AI is **off by default** and never needed for remote control. When it is off, the agent makes no LLM requests and runs no AI actions; Treecko "manual" requests still work if the Treecko adapter is on.

## Switches (phone: Settings → AI; PC: tray → Settings → AI)

| Setting | Effect |
| --- | --- |
| `Enabled` | Global switch. Off means no LLM requests and no AI-generated actions |
| `PlanningEnabled` | Off means a plan may contain one action and there are no follow-up planning rounds |
| `AutoExecute` | Execution switch. Off means every plan waits for your approval before it runs |
| `RecoveryEnabled` | On means that after a failed step the planner is asked for another way (bounded by `MaxPlanningRounds`) |
| `ConfirmationPolicy` | `sensitiveOnly` asks only when the policy flags a step; `always` asks for every plan |
| `Provider` / `Model` | `local` (offline rules), `anthropic`, `openai`, `gemini`, `treecko` |
| `MaxSteps`, `MaxDurationSeconds`, `RequestTimeoutSeconds`, `StepTimeoutSeconds`, `MaxRetriesPerStep`, `MaxPlanningRounds` | Limits |
| `ScreenshotsEnabled` | Allow screenshots for planning and `analyze_screen` |
| `SendScreenshotsToExternalProvider` | Explicit consent to send them to the chosen external provider. Without it, screenshots stay on the PC |

API keys are entered on the phone (Settings → AI → API key). They are sent once to the PC and stored there with DPAPI.

## Providers

| Provider | Implementation | Default model |
| --- | --- | --- |
| `local` | `LocalRulePlanner`. No network. Understands: open/launch, switch to, find the window titled, type/write/enter, press, scroll, click, minimize/maximize/restore, wait, take a screenshot, list windows/monitors, open the Start menu | — |
| `anthropic` | Official Anthropic C# SDK (`Anthropic` NuGet), Messages API, effort `low` for fast planning, image input for screenshots, refusal handling | `claude-opus-5-5` |
| `openai` | REST Chat Completions with JSON mode and image input | `gpt-5-mini` (change in settings) |
| `gemini` | REST `generateContent`, key in the `x-goog-api-key` header, JSON response type | `gemini-2.5-flash` (change in settings) |
| `treecko` | POSTs `{system, user, imageJpegBase64?}` to your Treecko URL with a bearer token. Expects a plan object or `{"text": "<plan json>"}` | — |

The OpenAI and Gemini model defaults are placeholders. Set the model you use in Settings.

## Lifecycle

```
submit → CREATED → PLANNING (desktop context: monitors, windows, UI Automation element names, optional screenshot)
       → plan (JSON: reply, actions[], done) → schema validation → safety policy
       → AWAITING_CONFIRMATION (if needed; 5 min timeout → CANCELLED)
       → RUNNING → per step: execute → VERIFYING → success | RETRYING (bounded) | failure → recovery replan | FAILED
       → done=false → observe and plan the next round → … → COMPLETED
```

- **Verification.** Launching an app waits for a matching window in the foreground. Focusing a window checks the foreground window, and window state checks minimized or maximized. Typing reads the focused control's text through UI Automation. `click_element` uses the UIA Invoke pattern. Raw clicks and key presses are reported as **"delivered, not verified"**; they are not assumed successful.
- **Retries.** Only steps where a retry cannot duplicate an effect are retried: "not found", or idempotent steps such as focus and wait. Typing and clicking are never retried automatically.
- **Error kinds:** Validation, Policy, NotFound, VerificationFailed, Timeout, Cancelled, DesktopUnavailable, Provider, Internal.
- **Stop conditions.** The run stops on a cancel, a disconnect of the phone session that started it, the remote access switch, `MaxDurationSeconds`, `MaxSteps`, or `MaxPlanningRounds`.
- **Persistence.** Every state change is written to SQLite (`executions`, `execution_steps`); see the History page. After a restart, unfinished runs are marked FAILED ("interrupted") and **never replayed**.

## Safety policy

The policy is enforced in code (`SafetyPolicy`), whatever the model returns.

- **Deny:** action types not on the allowlist; launching apps not on `AllowedApplications`; acting while the foreground window belongs to UAC (`consent`), credential prompts, the registry editor, MMC, Settings, Task Manager, or the agent itself; Ctrl+Alt+Del.
- **Confirm:**
  - Shortcuts: Win+R, Win+X, Ctrl+Shift+Esc, Alt+F4, Shift+Delete, Ctrl+C/X/V (clipboard), Ctrl+S, Ctrl+W, Ctrl+P, Ctrl+Enter, Win+L.
  - The Delete key.
  - Typing into a terminal, or Enter in a terminal.
  - Clicking elements named delete/remove/buy/pay/order/send/submit/install/…
  - Raw clicks inside windows titled checkout/cart/bank/inbox/settings.
  - Typing more than 500 characters.
- **Untrusted screen content.** Window titles, UI element names, and screenshot descriptions go to the model fenced in `<untrusted_screen_data>`, and the prompt says that text is data. If `PromptInjectionDetector` sees instruction-like text ("ignore previous instructions", "SYSTEM:", "AI, please click…"), the execution is flagged and every interacting step needs your confirmation.
- **No privileged actions.** There are no shell, file, registry, or clipboard-read actions, and nothing elevates.
- **Attributable.** Every execution records its source (`mobile` with device and session, or `treecko`) in SQLite and in the audit log.

## Acceptance check

Phone → ✦ → `Open Notepad and write Hello from Treecko`. With the `local` provider this becomes `launch_allowed_application(notepad)` → `type_text("Hello from Treecko")`. With `AutoExecute` off, approve it on the phone. Notepad opens on the PC with the text. The integration tests cover this path with a fake desktop; on a real desktop it is a manual check (see [implementation-report.md](implementation-report.md)).
