# ADR 0001: Modular monolith and media storage

## Modular monolith
One ASP.NET Core host (`api/src/Framily.Api`). Each feature area is a module (`IFramilyModule`) that registers its own
services and maps endpoints under `/api/<module>`. Shared infrastructure (persistence, audit, storage, jobs, web pipeline)
lives in `Shared/`. A module may not reach into another module's internals; cross-module calls go through interfaces.

## Media storage
`IMediaStorage` is S3-style (presigned upload/download URLs, private bucket). Locally it targets an S3-compatible container.
Azure Blob Storage is not S3-compatible. Decision: keep the interface storage-agnostic and add an Azure Blob adapter
(managed identity + user-delegation SAS) for production, because the Bicep template already provisions a private Blob
container. The adapter is `AzureBlobMediaStorage`, selected with `Storage:Provider=AzureBlob` (default `S3`). Uploads
return the header `x-ms-blob-type: BlockBlob`, which the client must send with the PUT. The user delegation key is cached
until shortly before it expires, and the storage account needs CORS for the web origin because the browser talks to it
directly.

## Background jobs
Quartz.NET with the in-memory store for now. The job is idempotent and `[DisallowConcurrentExecution]`.
Moving to the ADO.NET PostgreSQL job store (clustered) is a follow-up once the first real job (event reminders) lands.

## Audit log
`audit_entries` is append-only: an EF interceptor rejects update and delete.
