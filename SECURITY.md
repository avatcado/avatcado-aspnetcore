# Security policy

Report suspected vulnerabilities privately to [hello@avatcado.com](mailto:hello@avatcado.com). Include the affected package and runtime versions, impact and minimal steps using synthetic data. Keep sensitive issues out of public tickets until a fix is available.

Keep API keys and signing secrets in a server-side secret provider. Rotate exposed credentials promptly. Never log full URLs, request bodies, authorization headers, webhook payloads, callback signatures, signing secrets or customer numbers. Review custom HTTP logging, telemetry enrichment and proxy behavior.

Authenticate callbacks using the original bytes. Preserve all duplicate header values and use a synchronized server clock. Deduplicate using signed job or batch identities within the correct account. Treat delivery headers as unsigned routing information.

Use supported .NET versions with current security patches. Stop promotion on a failed compatibility, integrity or staging check.
