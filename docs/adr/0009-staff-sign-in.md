# ADR 0009: Staff sign in with their company account

**Status:** accepted

## Problem

Operators and approvers used API keys. A key can be passed on, has no second factor, and works until somebody remembers to revoke it after a person has left. "Two different people" is only as true as the keys are personal.

## Decision

**OpenID Connect, authorization code flow with PKCE, done by the server.** The console never handles a token of the identity provider. After the sign-in it holds a session of ours: 256 random bits in a cookie named `__Host-pse`, `HttpOnly`, `Secure`, `SameSite=Strict`. The database stores only their hash. This is the pattern that the IETF's guidance for browser-based applications calls a backend for frontend.

**The company gives the roles, we refuse unclear ones.** The ID token has to carry exactly one of `pse-operator`, `pse-approver`, `pse-auditor`. Somebody with two of them cannot sign in at all, because they could prepare a payout and approve it.

**The second factor is checked and not assumed.** The ID token has to say in `amr` or `acr` how the person signed in. An identity provider that does not report it does not fit, and Production refuses to start without this setting.

**A person stays the same person.** Approvals compare names, so the name is fixed at the first sign-in to the issuer and subject. A renamed account keeps it, and a second person with the same name gets a different one.

**Every request reads the session.** It ends after 15 minutes in which the person did nothing, after 10 hours in any case, when the person signs out, and at once when an approver locks them out here. That is for the case that cannot wait for the company's directory.

**An open page is not a person.** The console asks for news every few seconds. If that counted, an abandoned screen would stay signed in all day. So the console says with a header (`Pse-Person`) when somebody has used the keyboard or the mouse since the last request, and only such requests, and changes, keep the session open.

**After a session ran out, the password is asked for again.** The provider's own session usually lives longer than ours, and would let whoever finds the screen back in with one click. We ask with `prompt=login` and `max_age=0`, and then check in the signed `auth_time` that the provider did.

**Changes need a request from our own page.** Besides `SameSite=Strict`, the API checks `Sec-Fetch-Site`, or `Origin` where a browser does not send it.

**Signing out ends both sessions.** The provider is asked to end its own as well, with the ID token as proof of whose it is. Without that, Keycloak asks "do you want to sign out?", and whoever walks away from that question is still signed in. It works for a session that has already run out as well. This is the only moment at which the browser sees a token of the provider. The token opens nothing here.

API keys for staff still exist for the demo and the tests. `Access:StaffKeys=false` turns them off, and Production requires that. Merchants keep using keys: those belong to machines.

## Consequences

- Someone whose company account is closed keeps an open session for up to 10 hours, unless they are locked out here. Back-channel logout would close that gap and is not built.
- The keys that protect the few minutes of a sign-in are stored in the database, so that any copy of the API can finish what another began.
- Two accounts at the identity provider are two people to us. If somebody has one for daily work and one as an administrator, only one of them may be given a role here. No program can see that; whoever gives the roles has to.
- An identity provider that leaves `auth_time` out can be asked to ask again, but not checked.
- When the identity provider is down, nobody can sign in. Open sessions, merchants and the worker are not affected.

## Proven by

`SignInTests` against a stand-in that can issue wrong tokens (nonce, audience, issuer, expiry, signature), and `make production-drill` against a real Keycloak with password and one-time code.
