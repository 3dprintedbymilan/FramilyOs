# Email (SMTP) setup

Framily sends account emails (email confirmation, password reset) and notification emails (event invitations, reminders, removal requests, new members) through plain SMTP using MailKit. Without an SMTP server configured the API only writes the links to its log and marks notification emails as handled, so **password reset does not work for real users** until you do this.

## 1. Pick a provider
Any SMTP provider works. Cheap or free options:

| Provider | Free tier | Notes |
|---|---|---|
| Brevo (Sendinblue) | 300 emails/day | SMTP relay, easy domain verification, EU company |
| Mailgun | trial / pay as you go | Good deliverability, SMTP credentials per domain |
| Resend | 3000 emails/month | Has SMTP (`smtp.resend.com`, user `resend`, password = API key) |
| Postmark | 100 emails/month | Excellent deliverability, transactional only |
| Azure Communication Services Email | pay as you go | Native to Azure, needs a custom domain and SMTP username setup |
| Gmail / Microsoft 365 mailbox | included | Only for a personal low-volume start: app password required, daily limits, poor for a product |

Use a sender address on a domain you own (for example `no-reply@yourdomain.com`) and set up SPF, DKIM and DMARC records as the provider tells you, otherwise mail lands in spam.

## 2. Set the values in GitHub
The deploy workflow reads them from the `production` environment (Settings > Environments > production):

| Name | Kind | Example |
|---|---|---|
| `SMTP_HOST` | variable | `smtp-relay.brevo.com` |
| `SMTP_PORT` | variable | `587` (STARTTLS is used when offered) |
| `SMTP_USERNAME` | variable | the provider's SMTP login |
| `SMTP_FROM` | variable | `Framily <no-reply@yourdomain.com>` |
| `SMTP_PASSWORD` | secret | the provider's SMTP key/password |
| `REQUIRE_CONFIRMED_EMAIL` | variable | `false` at first, see below |

With the GitHub CLI:

```powershell
gh variable set SMTP_HOST --env production -R 3dprintedbymilan/FramilyOs --body "smtp-relay.brevo.com"
gh variable set SMTP_USERNAME --env production -R 3dprintedbymilan/FramilyOs --body "<login>"
gh variable set SMTP_FROM --env production -R 3dprintedbymilan/FramilyOs --body "no-reply@yourdomain.com"
gh secret set SMTP_PASSWORD --env production -R 3dprintedbymilan/FramilyOs
```

Then deploy by tagging `main` (for example `v0.8.1`). The password is stored as a Container App secret and never printed.

## 3. Verify
1. Open the live app, click "Forgot password?" for your own account and check that the email arrives.
2. Create an event in a space with two members and check the invitation email for the other member (members can switch these emails off in their profile).

## Email confirmation (important)
`REQUIRE_CONFIRMED_EMAIL=true` makes the API refuse sign-in until the email address is confirmed. Accounts created before SMTP was configured are unconfirmed, so keep this `false` until you have confirmed your own account by using "Send confirmation again" on the login screen, then switch it to `true` if you want it. New accounts always receive a confirmation email once SMTP is configured.

## Troubleshooting
- Nothing arrives: check the API container logs (`Sending account email failed` errors include the SMTP error). Notification emails are retried 3 times with backoff and the last error is stored on the notification row.
- Authentication errors: many providers need an SMTP-specific key, not your account password.
- Sender rejected: the `From` domain must be verified with the provider.

## What production uses today (Azure Communication Services Email)
Set up on 2026-12-01 by hand with the Azure CLI (not yet in `infra/main.bicep`, so this is drift to codify later):

| Item | Value |
|---|---|
| Communication service | `framily-comm` in `rg-framily-prod` (data location Europe) |
| Email service + domain | `framily-email`, Azure-managed domain `4820268c-1100-43b9-a9c0-35b3253f9201.azurecomm.net`, linked to `framily-comm` |
| Sender | `DoNotReply@4820268c-1100-43b9-a9c0-35b3253f9201.azurecomm.net` |
| SMTP | `smtp.azurecomm.net:587` (STARTTLS) |
| SMTP login | `<communication service>.<app client id>.<tenant id>` using the Entra app `framily-smtp` (role: Communication and Email Service Owner on `framily-comm`) |
| SMTP password | the app's client secret, stored as GitHub environment secret `SMTP_PASSWORD` and as the container secret `smtp-password` |

The client secret was created with a 2 year lifetime (expires around December 2028). To rotate it: `az ad app credential reset --id <app id> --display-name smtp --years 2` in Cloud Shell, update the GitHub secret `SMTP_PASSWORD`, and tag a release.

Mail from an Azure-managed domain may land in spam folders; a custom domain with SPF and DKIM (add it to the email service in the portal and link it) improves deliverability. Verified working: the password reset email arrived.

## Using your own sender domain (recommended for deliverability)
The Azure-managed sender `DoNotReply@<guid>.azurecomm.net` cannot be renamed, so mail often lands in spam and looks odd. With a domain you own (for example `yourdomain.com`):
1. In Cloud Shell: `az communication email domain create --domain-name yourdomain.com --email-service-name framily-email -g rg-framily-prod --location global --domain-management CustomerManaged`.
2. Read the DNS records to add (TXT verification, SPF TXT, two DKIM CNAMEs) with `az communication email domain show ... --query verificationRecords` and add them at your DNS provider, then start verification: `az communication email domain initiate-verification --domain-name yourdomain.com --email-service-name framily-email -g rg-framily-prod --verification-type Domain` (repeat for `SPF`, `DKIM`, `DKIM2`).
3. Link the verified domain to `framily-comm` (the same `az rest ... linkedDomains` call used for the managed domain, now with both domain ids).
4. Add a sender username, e.g. `no-reply`, and set the GitHub variable `SMTP_FROM` to `Framily <no-reply@yourdomain.com>`, then tag a release.
5. Add a DMARC record (`_dmarc` TXT, for example `v=DMARC1; p=none; rua=mailto:you@yourdomain.com`).

## Email confirmation at registration
`REQUIRE_CONFIRMED_EMAIL=true` (production default since v0.8.3): new accounts must click the link in the confirmation email before they can sign in. Accounts that were created before this are unconfirmed; they can use "Send confirmation again" on the sign-in screen, and completing a password reset also confirms the address.
