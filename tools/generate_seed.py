#!/usr/bin/env python3
"""Generate src/FakeServiceControl/Data/seed.json deterministically.

The seed describes ONE incident on a fictional shop (Sales / Billing / Payments /
Shipping / Documents endpoints). Times are stored as "minutes ago" so the fake
always looks fresh when it starts. See docs/SCENARIO.md for the answer key.

    python3 tools/generate_seed.py
"""
import hashlib
import json
import math
import pathlib
import random
import uuid

rng = random.Random(42)
OUT = pathlib.Path(__file__).resolve().parent.parent / "src/FakeServiceControl/Data/seed.json"

HOSTS = {
    "Sales.Api": "sales-api-6c8d9b7f5-4kq2m",
    "Sales.Endpoint": "sales-endpoint-5f7c8d6b9-t7x9p",
    "Billing.Endpoint": "billing-endpoint-7d9f6c5b4-x2k8p",
    "Payments.Endpoint": "payments-endpoint-6b8f7d5c9-m4n7q",
    "Shipping.Endpoint": "shipping-endpoint-5d7b9c6f8-j8w3r",
    "Documents.Endpoint": "documents-endpoint-7c6d8b5f9-z5c2v",
    "Legacy.Importer": "legacy-importer-0",
}


def guid(label: str) -> str:
    return str(uuid.UUID(hashlib.md5(label.encode()).hexdigest()))


def ep(name: str) -> dict:
    return {"name": name, "host_id": guid("host:" + name), "host": HOSTS[name]}


def money() -> float:
    return round(rng.uniform(9, 480), 2)


# ---- stack traces (fictional paths; "/_/" is what deterministic builds emit) ----
NSB_TAIL = (
    "   at NServiceBus.InvokeHandlerTerminator.Terminate(IInvokeHandlerContext context)\n"
    "   at NServiceBus.LoadHandlersConnector.Invoke(IIncomingLogicalMessageContext context, Func`2 stage)"
)

SQL_STACK = (
    "   at Microsoft.Data.SqlClient.SqlConnection.OnError(SqlException exception, Boolean breakConnection, Action`1 wrapCloseInAction)\n"
    "   at Microsoft.Data.SqlClient.SqlCommand.InternalEndExecuteNonQuery(IAsyncResult asyncResult, Boolean isInternal, String endMethod)\n"
    "   at Microsoft.Data.SqlClient.SqlCommand.ExecuteNonQueryAsync(CancellationToken cancellationToken)\n"
    "   at Billing.Endpoint.Data.PaymentRepository.SavePaymentAsync(Payment payment) in /_/src/Billing.Endpoint/Data/PaymentRepository.cs:line 58\n"
    "   at Billing.Endpoint.Handlers.ChargeCardHandler.Handle(ChargeCard message, IMessageHandlerContext context) in /_/src/Billing.Endpoint/Handlers/ChargeCardHandler.cs:line 41\n"
    + NSB_TAIL
)
NRE_STACK = (
    "   at Sales.Endpoint.Pricing.DiscountCalculator.Apply(Order order) in /_/src/Sales.Endpoint/Pricing/DiscountCalculator.cs:line 27\n"
    "   at Sales.Endpoint.Handlers.PlaceOrderHandler.Handle(PlaceOrder message, IMessageHandlerContext context) in /_/src/Sales.Endpoint/Handlers/PlaceOrderHandler.cs:line 38\n"
    + NSB_TAIL
)
HTTP_STACK = (
    "   at System.Net.Http.HttpConnectionPool.ConnectAsync(HttpRequestMessage request, Boolean async, CancellationToken cancellationToken)\n"
    "   at System.Net.Http.HttpConnectionPool.CreateHttp11ConnectionAsync(HttpRequestMessage request, Boolean async, CancellationToken cancellationToken)\n"
    "   at Payments.Endpoint.Gateway.PaymentGatewayClient.AuthorizeAsync(AuthorizeRequest request) in /_/src/Payments.Endpoint/Gateway/PaymentGatewayClient.cs:line 34\n"
    "   at Payments.Endpoint.Handlers.AuthorizePaymentHandler.Handle(AuthorizePayment message, IMessageHandlerContext context) in /_/src/Payments.Endpoint/Handlers/AuthorizePaymentHandler.cs:line 29\n"
    + NSB_TAIL
)
JSON_STACK = (
    "   at System.Text.Json.ThrowHelper.ReThrowWithPath(ReadStack& state, Utf8JsonReader& reader, Exception ex)\n"
    "   at System.Text.Json.Serialization.JsonConverter`1.ReadCore(Utf8JsonReader& reader, JsonSerializerOptions options, ReadStack& state)\n"
    "   at NServiceBus.Serializers.SystemJson.JsonMessageSerializer.Deserialize(ReadOnlyMemory`1 body, IList`1 messageTypes)\n"
    "   at NServiceBus.DeserializeMessageConnector.Invoke(IIncomingPhysicalMessageContext context, Func`2 next)"
)
IO_STACK = (
    "   at Interop.ThrowExceptionForIoErrno(ErrorInfo errorInfo, String path, Boolean isDirError)\n"
    "   at Documents.Endpoint.Rendering.InvoiceWriter.WriteAsync(Invoice invoice) in /_/src/Documents.Endpoint/Rendering/InvoiceWriter.cs:line 51\n"
    "   at Documents.Endpoint.Handlers.GenerateInvoiceHandler.Handle(GenerateInvoice message, IMessageHandlerContext context) in /_/src/Documents.Endpoint/Handlers/GenerateInvoiceHandler.cs:line 24\n"
    + NSB_TAIL
)


def exc(type_, message, source, stack):
    return {"exception_type": type_, "message": message, "source": source, "stack_trace": stack}


EXC_SQL = exc("Microsoft.Data.SqlClient.SqlException",
              "Execution Timeout Expired. The timeout period elapsed prior to completion of the operation or the server is not responding.",
              "Core Microsoft SqlClient Data Provider", SQL_STACK)
EXC_NRE = exc("System.NullReferenceException", "Object reference not set to an instance of an object.",
              "Sales.Endpoint", NRE_STACK)
EXC_HTTP = exc("System.Net.Http.HttpRequestException",
               "Connection refused (gateway.payments-provider.example:443)", "System.Net.Http", HTTP_STACK)
EXC_JSON = exc("System.Text.Json.JsonException",
               "The JSON value could not be converted to System.Guid. Path: $.OrderId | LineNumber: 0 | BytePositionInLine: 15.",
               "System.Text.Json", JSON_STACK)


def exc_io(i):
    return exc("System.IO.IOException",
               f"The process cannot access the file '/var/invoices/INV-2026-{4100 + i}.pdf' because it is being used by another process.",
               "System.Private.CoreLib", IO_STACK)


# ---- message bodies ----
def body_charge(i):
    return {"OrderId": guid(f"order:A{i}"), "CustomerId": guid(f"cust:A{i}"), "Amount": money(), "Currency": "GBP"}


def body_place(i):
    # the clue for the NullReferenceException: every failing PlaceOrder has PromoCode = null
    return {"OrderId": guid(f"order:B{i}"), "CustomerId": guid(f"cust:B{i}"), "PromoCode": None,
            "Lines": [{"Sku": f"SKU-{1000 + rng.randint(1, 80)}", "Quantity": rng.randint(1, 4), "UnitPrice": money()}]}


def body_auth(i):
    return {"PaymentId": guid(f"pay:C{i}"), "OrderId": guid(f"order:C{i}"), "Amount": money(), "Currency": "GBP", "Token": "tok_redacted"}


def body_ship(i):
    return {"OrderId": None, "Address": {"Line1": "1 Example Street", "City": "Cardiff", "Postcode": "CF10 1AA"}}


def body_invoice(i):
    return {"InvoiceId": guid(f"inv:E{i}"), "OrderId": guid(f"order:E{i}"), "Format": "pdf"}


# ---- minutes-ago samplers ----
def ramp_up(n, span):
    """More recent = denser (incident is getting worse)."""
    return sorted(0.5 + (span - 0.5) * (1 - math.sqrt(rng.random())) for _ in range(n))


def steady(n, start, end):
    step = (start - end) / max(n - 1, 1)
    return [max(end, start - i * step + rng.uniform(-1.2, 1.2)) for i in range(n)]


def uniform(n, lo, hi):
    return sorted(rng.uniform(lo, hi) for _ in range(n))


CLUSTERS = [
    # key, count, message_type, sender, receiver, exception factory, body factory, minutes-ago list, retry outcome
    ("A", "Billing.Messages.ChargeCard", "Sales.Endpoint", "Billing.Endpoint", lambda i: EXC_SQL, body_charge, ramp_up(90, 95), "succeeds"),
    ("B", "Sales.Messages.PlaceOrder", "Sales.Api", "Sales.Endpoint", lambda i: EXC_NRE, body_place, steady(35, 240, 4), "fails"),
    ("C", "Payments.Messages.AuthorizePayment", "Billing.Endpoint", "Payments.Endpoint", lambda i: EXC_HTTP, body_auth, uniform(20, 36, 58), "succeeds"),
    ("D", "Shipping.Messages.ShipOrder", "Legacy.Importer", "Shipping.Endpoint", lambda i: EXC_JSON, body_ship, uniform(6, 8, 300), "fails"),
    ("E", "Documents.Messages.GenerateInvoice", "Billing.Endpoint", "Documents.Endpoint", exc_io, body_invoice, uniform(9, 10, 360), "succeeds"),
]


def make(key, i, mtype, sender, receiver, exception, body, failed_ago, status, outcome):
    mid = guid(f"msg:{key}{i}")
    return {
        "id": guid(f"fm:{key}{i}"),
        "message_id": mid,
        "conversation_id": guid(f"conv:{key}{i}"),
        "message_type": mtype,
        "sending_endpoint": ep(sender),
        "receiving_endpoint": ep(receiver),
        "queue_address": receiver,
        "sent_minutes_ago": round(failed_ago + rng.uniform(0.3, 1.5), 2),
        "failed_minutes_ago": round(failed_ago, 2),
        "status": status,
        "attempts": 1,
        "exception": exception,
        "body": json.dumps(body),
        "fixture_retry_outcome": outcome,
    }


messages = []
for key, mtype, sender, receiver, exc_fn, body_fn, times, outcome in CLUSTERS:
    for i, ago in enumerate(times):
        messages.append(make(key, i, mtype, sender, receiver, exc_fn(i), body_fn(i), ago, "unresolved", outcome))

# older, already-handled noise: resolved SQL timeouts from yesterday, archived importer failures
c = CLUSTERS[0]
for i, ago in enumerate(uniform(12, 1500, 1700)):
    messages.append(make("Ar", i, c[1], c[2], c[3], EXC_SQL, body_charge(i), ago, "resolved", "succeeds"))
d = CLUSTERS[3]
for i, ago in enumerate(uniform(8, 2900, 3100)):
    messages.append(make("Dr", i, d[1], d[2], d[3], EXC_JSON, body_ship(i), ago, "archived", "fails"))

OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text(json.dumps({"messages": messages}, indent=1))

from collections import Counter
print(f"wrote {len(messages)} messages -> {OUT.relative_to(OUT.parents[3])}")
print(Counter((m["status"]) for m in messages))
