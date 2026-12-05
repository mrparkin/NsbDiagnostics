# The seeded incident (answer key)

Fictional shop: Sales, Billing, Payments, Shipping, Documents endpoints. All data is invented.
Times are relative to when FakeServiceControl starts. Regenerate with `python3 tools/generate_seed.py`.

160 unresolved failures in 5 groups, plus 12 resolved and 8 archived (noise that must not show up in groups).

| Group | Count | Endpoint | Pattern | Root cause | Retry? |
|---|---|---|---|---|---|
| `SqlException` (execution timeout) in `PaymentRepository.SavePaymentAsync` | 90 | Billing | started ~95 min ago, **accelerating** | database contention/timeouts | Safe once the DB is healthy (retry succeeds) |
| `NullReferenceException` in `DiscountCalculator.Apply` | 35 | Sales | steady trickle since ~240 min ago (**longest running**) | bug: every failing `PlaceOrder` has `PromoCode: null` (visible in the body) | **No - fails again.** Needs a code fix |
| `HttpRequestException` (connection refused) to payments gateway | 20 | Payments | burst 36-58 min ago, **has stopped** | external gateway outage, over now | Safe (retry succeeds) |
| `IOException` file in use | 9 | Documents | sporadic over 6 h | file lock on invoice PDF | Safe (retry succeeds) |
| `JsonException` null `OrderId` | 6 | Shipping | scattered over 5 h, all from `Legacy.Importer` | bad upstream data | **No - poison.** Fix or archive |

What a good investigator concludes for "why is the Billing queue backing up?": the SQL timeouts are
the dominant and *worsening* cause; the NRE is older and smaller but will never clear by itself; the
gateway problem is already over; do not blanket-retry because two groups are poison.

Fixture behaviour: retrying moves messages to `retryissued`, then after `FakeServiceControl:RetryDelaySeconds`
(default 5) transient groups become `resolved` and poison groups return to `unresolved` with
`number_of_processing_attempts` incremented. The poison/transient flag is a hidden fixture detail
(`fixture_retry_outcome` in the seed) and is never exposed by the API.
