# Changelog

## Unreleased

The first `0.1.0` candidate targets ASP.NET Core 10 and 11.

- Bind and validate server options at startup with request-scoped SDK clients and customizable HTTP handlers.
- Check VAT, GST and EORI formats through DataAnnotations and explicitly request remote verification.
- Distinguish fresh registration answers, stale or fallback data, outages and disabled checks.
- Verify bounded raw callbacks with the SDK's signature verifier and cancellation support.
- Exercise local fakes, MVC, an in-memory checkout application and clean NuGet consumers on both runtimes.
- Require matching identities, credential mode, source and fresh metadata for positive and negative checks.
- Reject webhook bodies that disagree with the declared length and verify distinct .NET 10 and 11 test reports.
