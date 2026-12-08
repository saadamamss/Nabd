# Claims ledger — every public sentence has a row here

**Created:** 2026-12-06 (P7 spec 02, S1) · **Owner:** the founder · **Last reviewed:** 2026-12-08.

This is the single ledger for anything Nabd says in public — the landing page (spec 02 S2), the
one-pager (S3), and the legal pages (spec 04). A sentence may not appear on a public surface unless its
`data-claim` id has a **publishable** row here (`evidence` or `draft-ar`; never `pending` or `retired`). The
copy tests in `src/Web/Nabd.Web/src/app/{landing-copy,one-pager-copy}.spec.ts` refuse an id that is not in
this file or whose row is not publishable; the legal copy test does the same for `l-*` ids.

## How to read a row

| column | meaning |
|---|---|
| **id** | the `data-claim` value used in the HTML/Markdown; never renamed casually, because tests and pages point at it |
| **claim (EN)** | the exact sentence the page may say, English |
| **claim (AR)** | the same sentence in Arabic — **the owner's text since 2026-12-07** (the seven publishable rows), and from 2026-12-08 the five legal rows as he approved them verbatim; a new row is an agent draft until he edits or approves it (RULES §2.7), never published while the row says `draft-ar` |
| **evidence** | the file, test, measurement or ruling that is true **today** — with a pointer precise enough to re-check |
| **last true** | the date that evidence was last checked or refreshed |
| **status** | `evidence` = publishable as written; `draft-ar` = EN + evidence exist, the AR cell is still the agent's draft and must not be published; `pending` = evidence does not exist yet — the sentence must not be written anywhere public; `retired` = canceled by the owner and kept for history, never used on a public surface |

A row marked `draft-ar` on 2026-12-06 becomes `evidence` when the owner replaces the AR cell with his own
text, or approves the draft as written — on 2026-12-08 he approved all five legal rows without an edit. A row
marked `pending` becomes `draft-ar` only when its evidence lands and someone re-checks it. A row
marked `retired` is canceled: it stays in the table so the decision is traceable, but no page, sheet or legal
document may use its id or sentence again. `c-simulator` is the first retired row (2026-12-06).

## Rules this ledger enforces

- **A number is a design target until a results row exists** (`plan/09 §9`). Measured evidence is quoted here,
  not on the page.
- **No row, no sentence.** That includes a sentence that "everyone knows" is true.
- **Forbidden everywhere**, regardless of evidence (spec 02 D4): any availability percentage, "mission-critical",
  "guaranteed", "unlimited", "AI", "real-time", "zero downtime", "trusted by", "ISO", "SOC 2", customer counts,
  and invented latency numbers. Measured latency stays in this ledger as evidence, never in page copy.
- **The AR text is the owner's.** He reviewed all seven publishable Arabic cells on 2026-12-07 and they are now
  `evidence`, not drafts. A new claim's Arabic starts as an agent draft and stays `draft-ar` until he edits it.

## The claims

| id | claim (EN) | claim (AR — owner's text) | evidence (today) | last true | status |
|---|---|---|---|---|---|
| `c-threshold` | Nabd checks each reading against the limits you set and alerts you when one crosses. | يراجع نبض كل قراءة وفق الحدود التي تحددها، وينبّهك فور تجاوز أي حد. | `tests/Nabd.IsolationSuite/AlertLifecycleTests.cs` — `a_crossing_opens_exactly_one_alert_with_the_observed_value`, `a_restore_auto_resolves_the_open_alert`, `a_crossing_inside_the_cooldown_is_suppressed_but_logged` (suite 474/474). Acceptance #2 (`phases/P4/12-gate-verdict.md:16`): alert visible **153 ms** after the firing reading in-process, **+0.474 s** through the real door (`docs/perf/2026-11-22-p4-warmup-demo.md:33`), 1 alert / 1 email, dedup held. | 2026-12-06 (suite); 2026-11-22 (latency) | `evidence` |
| `c-offline` | If a device stops reporting past its window, one alert is raised, and it resolves when the device returns. | إذا توقّف جهاز عن إرسال القراءات وتجاوز المهلة المحددة، يصدر تنبيه واحد، ويُغلق تلقائيًا عند عودة الجهاز. | `tests/Nabd.IsolationSuite/OfflineWatchdogTests.cs` — `a_dead_device_fires_exactly_once_after_its_window`, `the_return_auto_resolves_with_the_true_gap`, `a_revoked_device_is_never_reported_offline` (suite 474/474). Acceptance #3 (`phases/P4/12-gate-verdict.md:16`): offline after **60.9 s** on a 60 s window, true gap **1.02 min**, 0 duplicates. | 2026-12-06 (suite); 2026-11-22 (timing) | `evidence` |
| `c-history` | Readings and alerts are kept, so you can look back at what happened to an asset. | تُحفظ القراءات والتنبيهات لتتمكن من مراجعة ما حدث لأي أصل في أي وقت. | `tests/Nabd.IsolationSuite/AssetHistoryTests.cs` — `source_selection_switches_at_the_documented_boundaries`, `a_full_raw_day_is_fifty_eight_second_buckets_and_never_more_than_the_cap`, `a_two_device_bucket_is_the_weighted_mean_and_edges_keep_their_real_count` (suite 474/474); `db/migrations/0029__history_aggregates.sql`; the `/assets/:id/history` page. | 2026-12-06 | `evidence` |
| `c-simulator` | A simulator device sends readings like a real one, so you can try the whole loop without hardware. | جهاز محاكٍ يرسل قراءات كجهاز حقيقي، لتجربة الحلقة كاملة دون أجهزة. | `src/Tools/Nabd.Simulator` (the tool) and `tests/Nabd.IsolationSuite/SimulatorToolTests.cs` — 6 facts, including `payload_matches_the_wire_contract_byte_for_byte`; the G5 walk used an ingested reading from the same door (`docs/gate/2026-12-03-g5-onboarding.md`, step 7). **Retired 2026-12-06 by the owner's ruling:** the simulator is canceled as a customer surface and stays internal/dev-only; this sentence must not appear on any public surface. | 2026-12-06 | `retired` |
| `c-generic` | The model is not cold-chain-specific: a template carries the sensor channels, and any asset can be modelled. | النظام ليس مقتصرًا على سلسلة التبريد؛ فالقالب يضم قنوات الاستشعار ويمكن نمذجة أي أصل. | `assets.asset_type_templates` + `assets.channel_definitions` are data, not code (`db/migrations/0002__assets.sql:4`), each channel with its own `unit` and `data_type`; `src/Modules/Assets/Nabd.Assets/TemplateCatalog.cs` reads whatever rows are alive; the G5 walk created a `fridge` asset from the catalog (`docs/gate/2026-12-03-g5-onboarding.md`, steps 3–4); acceptance #9. **Limit:** a new template is a data row plus an admin/deploy step — there is no tenant-facing template editor, so the page must not imply self-serve templates. | 2026-12-06 | `evidence` |
| `c-price` | Pricing on request — tell us the assets you run and we will send the Starter terms in writing. | التسعير حسب الطلب؛ أخبرنا بعدد الأصول التي تشغّلها وسنرسل لك شروط باقة Starter كتابيًا. | The owner's ruling, 2026-12-06 (spec 02 D5, `phases/P7/NOTES.md` decision 3): no figure is published. The internal anchor — Starter **$25/month + $4 per asset**, assets 1–10, introductory (`plan/01 §5.2`) — is **not** page copy, and no EGP list is implied. The price lives in this row only; terms reference it, they do not restate it. | 2026-12-06 | `evidence` |
| `c-isolation` | Each workspace's data is isolated in the database, and that isolation is tested automatically. | بيانات كل مساحة عمل معزولة في قاعدة البيانات، ويُختبر هذا العزل آليًا. | NFR-06 (`plan/02:122`): no tenant can read or write another's data through any API path. `Nabd.IsolationSuite` **474/474** (2026-12-06) and the architecture wall **20/20**; `RouteWallTests.cs`, `AuthorizationMatrixTests.cs`, and `AlertLifecycleTests.the_wall_refuses_every_cross_tenant_reach`; RLS is the two-lock design in the migrations. | 2026-12-06 | `evidence` |
| `c-arabic` | Arabic and English, right-to-left and left-to-right, both first-class. | العربية والإنجليزية، من اليمين إلى اليسار ومن اليسار إلى اليمين، وكلاهما مدعوم بالكامل. | The owner's acceptance #8 walk, 2026-12-03, across every page in both locales (`phases/P5/11-gate-verdict.md:39`): locale persists across logout/login, RTL mirrors layout, numbers and evidence stay LTR, no untranslated string in either direction. Dictionary parity is enforced by the web suite. | 2026-12-03 | `evidence` |
| `c-data` | Your data is yours: export and delete on request. | بياناتك ملكك: تصدير وحذف عند الطلب. | **Both halves exist and are proven.** `scripts/export-tenant.sql` — eight modules + a manifest, 5/5 facts, rig runs 2026-12-08 (518,389 readings in 1.96 s; 18 rows with alert JSON). `scripts/erase-tenant.sql` — 4/4 facts, a real 9,189,402-row tenant erased on the rig 2026-12-08. Both are owner-run and on request; the dashboard/API export is V1 (spec 04 D15), so no page may say "download it yourself". Where this sentence goes is spec 02's decision, not this slice's. | 2026-12-08 | `evidence` |
| `l-isolation` | Each workspace's data lives in a database we operate, with row-level isolation per workspace, and that isolation is tested automatically. | بيانات كل مساحة عمل محفوظة في قاعدة بيانات نشغّلها، مع عزْل على مستوى الصف لكل مساحة عمل، ويُختبر هذا العزل آليًا. | NFR-06 (`plan/02:122`); `Nabd.IsolationSuite` **474/474** (measured 2026-12-06, recorded in the `c-isolation` row above) and the architecture wall **20/20**; `tests/Nabd.IsolationSuite/RouteWallTests.cs`, `AuthorizationMatrixTests.cs`, and `AlertLifecycleTests.the_wall_refuses_every_cross_tenant_reach`; RLS is the two-lock design in the migrations. Re-check: `dotnet test tests/Nabd.IsolationSuite`. | 2026-12-07 (pointers); 2026-12-06 (suite) | `evidence` |
| `l-retention` | Readings are kept for 180 days by a scheduled policy, then dropped. Aggregates built from them are kept longer. | تُحفظ القراءات مدة 180 يومًا بسياسة مجدولة، ثم تُحذف. أما البيانات المجمّعة المشتقة منها فتُحفظ لمدة أطول. | NFR-11 (`plan/02`): raw readings 180 days, aggregates longer. `db/migrations/0047__retention.sql`: `add_retention_policy('telemetry.readings', interval '180 days', if_not_exists => true)`, applied on the dev rig 2026-12-07 19:04:39Z and listed in `timescaledb_information.jobs` as a daily `policy_retention`; the continuous aggregates carry no retention policy, so they outlive the raw rows. `tests/Nabd.IsolationSuite/RetentionPolicyTests.cs` — 6 facts, **6/6** (the policy's `drop_after` is 180 days; a 200-day-old reading is dropped, a 179-day-old one is not; no policy on `device_status`). | 2026-12-07 | `evidence` |
| `l-export` | If you ask us to export your data, we produce CSV files of everything the workspace holds — assets, devices, readings, alerts, rules and users — and hand them to you within 30 days of a verified request. | إذا طلبت تصدير بياناتك، نُنتج ملفات CSV لكل ما تحتويه مساحة عملك — الأصول والأجهزة والقراءات والتنبيهات والقواعد والمستخدمين — ونسلّمها إليك خلال 30 يومًا من طلب موثّق. | `scripts/export-tenant.sql` + `scripts/export-tenant.sh` (owner-run; the database writes the CSVs, the wrapper copies them out). Eight modules — tenant+users, assets, devices, rules, readings (**one file per UTC month**), alerts, feedback, channels — plus a `manifest.csv` that also records what was excluded and why. No `password_hash`, `token_hash` or `link_code_hash`. `tests/Nabd.IsolationSuite/TenantExportTests.cs` — **5/5** (an unclassified table aborts and is named · the 8 modules with exact counts · no other tenant's rows · an unknown tenant writes headers and warns · one readings file per month). Rig 2026-12-08: `gate-read` — **518,389 readings** in **1.96 s** across two months; `S1 Run` — 18 rows including the alert JSON. **Limit:** manual and on request; there is no self-serve download (UC-10 is V1, spec 04 D15). | 2026-12-08 | `evidence` |
| `l-erasure` | If you ask us to delete your workspace, we delete it from the live database, including its readings, alerts, assets, devices, rules and user accounts. | إذا طلبت حذف مساحة عملك، نحذفها من قاعدة البيانات الحيّة، بما في ذلك قراءاتها وتنبيهاتها وأصولها وأجهزتها وقواعدها وحسابات مستخدميها. | `scripts/erase-tenant.sql` + `scripts/erase-tenant.sh` (owner-run, dry run by default, one transaction); it discovers every table carrying `tenant_id` and aborts naming any unlisted one, refuses an unknown tenant, deletes the two caggs' materialized stores as well, and re-counts everything before it commits. `tests/Nabd.IsolationSuite/TenantErasureTests.cs` — **4/4** (guard, dry run, execute leaves 0 in all 16 tables + tenant gone, both caggs 0). Run on the dev rig 2026-12-08: tenant `gate-b-1796177027`, **9,189,402 rows** deleted in 1m31s, every table independently re-counted at 0. **Limit:** backups — there is no backup job yet, so this sentence must never be read as "and from backups" (D9). | 2026-12-08 | `draft-ar` |
| `l-cookie` | We set exactly one cookie, nabd_refresh. It is HttpOnly, it is sent only to the sign-in endpoints, and it exists so you stay signed in. We set no analytics, advertising or third-party cookie, and no third-party script runs. | نضع ملف تعريف ارتباط واحدًا فقط باسم nabd_refresh. وهو غير متاح لجافاسكريبت، ويُرسل إلى نقاط الدخول فقط، ووجوده لبقائك مسجّل الدخول. لا نضع أي ملف تعريف ارتباط للتحليلات أو للإعلانات أو لأي طرف ثالث، ولا يعمل أي سكربت لطرف ثالث. | `src/Hosts/Nabd.ApiHost/Controllers/AuthController.cs:32` — `private const string RefreshCookie = "nabd_refresh"`; `:81-88` sets `HttpOnly = true`, `Secure` outside Development, `SameSite = Strict`, `Path = "/api/v1/auth"`, `IsEssential = true`; `:92` is the only `Response.Cookies.Append`. A grep of `src/Hosts` for any other cookie name returns **0**. `src/Web/Nabd.Web/src/index.html` loads no third-party script (no `src` attribute on any script tag). | 2026-12-07 | `evidence` |
| `l-staff` | You and the users in your workspace see its data. Support staff can see the workspace's name, whether it is active, your users' email addresses, three counts — active assets, active devices, and readings in the last 24 hours — and feedback you send us. They cannot open your readings or your alerts. | أنت ومستخدمو مساحة عملك ترون بياناتها. فريق الدعم يمكنه رؤية اسم مساحة العمل وحالتها وبريد مستخدميها وثلاثة أعداد فقط — الأصول النشطة والأجهزة النشطة وعدد القراءات في آخر 24 ساعة — وكذلك الملاحظات التي ترسلها إلينا. ولا يمكنه فتح قراءاتك أو تنبيهاتك. | The platform console's doors: `src/Hosts/Nabd.ApiHost/Controllers/AdminController.cs:13` `GET /api/v1/platform/tenants` (shape `TenantFleetSnapshot` = name, locale, active, created, `ActiveAssets`, `ActiveDevices`, `Readings24h` — `src/Modules/Admin/Nabd.Admin.Contracts/AdminContracts.cs:16`), `:28` `GET /api/v1/platform/feedback` over `feedback.messages`, `PlatformUsersController.cs:22` `GET /api/v1/platform/users`, `PlatformAdminsController.cs:17` admins, plus tenant disable/enable and role set. A grep for readings, alerts or telemetry across `AdminController.cs` and every `Platform*Controller.cs` returns **0** — no platform door reads telemetry or alerts. | 2026-12-07 | `evidence` |
| `l-no-cert` | We hold no security certification, and we make no certification claim. | لا نحمل أي شهادة أمنية، ولا نقدّم أي ادعاء بشأن الحصول على شهادة. | The owner's posture: `plan/07 §12` and `plan/02 NFR-05` — no certification exists while it would be an unearned claim. Enforced by absence: a grep for ISO or SOC 2 across `src/Web/Nabd.Web/public/legal/` and `src/LandingWeb/index.html` returns **0**, and the forbidden-phrase fact in `src/Web/Nabd.Web/src/app/legal-copy.spec.ts` refuses both words on the legal pages. | 2026-12-07 | `evidence` |

### The price footnote (`c-price`), exact

> Pricing on request — tell us the assets you run and we will send the Starter terms in writing.

The page and the one-pager carry that sentence; the contact link waits for spec 04's `[EMAIL]` placeholder,
until the owner supplies the real address. No monthly figure, per-asset rate, currency, "starting at",
strike-through or "contact us for a quote" variant. The footnote is part of the claim; the copy tests refuse
`c-price` if the ledger row lacks it.

## Deliberately not claimed

- **Uptime, availability, SLA, certifications.** `plan/07 §12` and `plan/02 NFR-05` forbid the claim while none
  exists; the legal pages say so in one sentence each (spec 04 D9), which is a disclaimer, not a claim row.
- **Latency and throughput numbers.** Measured and kept as evidence above; a marketing number from a dev laptop
  is not a promise. NFR-01's 2,000.2 rows/s (2026-11-28) and the 153 ms alert stay here.
- **Customer counts, logos, "trusted by", case studies.** There are none.
- **"AI", "real-time", "zero downtime", "unlimited".** Forbidden words, not claims to be softened.
- **The simulator as a customer feature.** `c-simulator` is retired (2026-12-06); the tool stays internal and
  no page, sheet or legal document may mention it.
- **Templates as a self-serve feature.** See `c-generic`'s limit.

## Not in this ledger yet (by design)

The legal claims are added by **spec 04**, each only when its evidence is true (spec 04 D4). They are not
pre-written, because a row that anticipates its evidence is exactly the dishonesty this ledger exists to stop.

- **Added by S1 (2026-12-07):** `l-isolation`, `l-cookie`, `l-staff`, `l-no-cert` — each has evidence that
  exists today, and the pages carrying them are DRAFT-bannered and unpublished. All four moved to `evidence` on
  2026-12-08 when the owner approved their Arabic as written.
- **Added by S2 (2026-12-07):** `l-retention` — the 180-day policy is applied and running on the dev rig, and
  `RetentionPolicyTests` proves it; the sentence states only what the policy does today. He approved its Arabic
  verbatim on 2026-12-08, so the row is `evidence` too.
- **Added by S3 (2026-12-08), `draft-ar`:** `l-erasure` — the script exists, the four facts are green, and it
  erased a real 9.19 M-row tenant on the dev rig with every table re-counted at 0. The sentence says "live
  database" on purpose: backups are not covered (no backup job exists), and the row's evidence says so.
- **Added by S4 (2026-12-08):** `l-export` — the script exists, the five facts are green, and it exported two
  real rig tenants (518,389 readings in 1.96 s across two months; 18 rows including the alert JSON). The
  sentence says "hand them to you within 30 days of a verified request" — an operator promise, which is exactly
  what a manual script can keep; it must never become "download it yourself" while UC-10 is V1. He approved its
  Arabic as written the same day ("done, all done", the reply to the list that asked for it), so the row is
  `evidence` — the same approval-as-written rule as the five rows on 2026-12-08. `c-data` moved `pending` →
  `evidence` too: both halves now exist, and its Arabic was already his.
