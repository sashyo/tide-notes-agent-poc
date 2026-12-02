# Tide Notes: a notes app with an AI agent that encrypts and decrypts on the backend

Notes are locked (encrypted) and unlocked (decrypted) by a .NET backend through Tide's Asgard SDK.
The Tide network does the cryptography, and the backend never holds a key. An AI agent sits in the
backend and can search, read and create notes, using the signed-in user's delegated approval.

**The server can read plaintext.** This is the backend-locking design (Asgard `Lock()` / `Unlock()`),
not browser end-to-end encryption. The server decrypts to answer requests, and the agent's model
provider receives the note text it reads. If you need data the server must never see, use the browser
E2EE template instead (`templates/nextjs-e2ee-vault`); the agent cannot work on that data by design.

## Realm state (set up on this machine)

- Realm `tidenotes`, licensed to the email you gave; IGA enabled with `iga.attestor=tide`.
- Public client `browser-login-page` (audience mapper for `tidenotes-backend`).
- Backend client `tidenotes-backend`, `tide-mtls` authenticator, enrolled (certificate approved).
- Roles `_tide_note.encrypt` / `_tide_note.decrypt`, assigned to user `sasha`.
- Adapter configs are in `client/tidecloak.json` and `appsettings.json`. The enrollment token lives in .NET user-secrets, not in the repo.

## Layout

```
server/TideNotes.Server/          .NET 10 API + agent (Asgard + Anthropic SDK)
  Program.cs                     Asgard setup, policy, DI
  Notes/TideNoteCrypto.cs        Lock / Unlock through Asgard; policy setup
  Notes/NoteService.cs           storage + crypto; owner id always from the token
  Notes/NoteStore.cs             JSON-file store of ciphertext only
  Notes/NotesController.cs       REST: /api/notes
  Agent/NotesAgent.cs            tool-use loop on the Claude Messages API
  Agent/NoteTools.cs             search_notes, read_note, create_note (no delete)
  Agent/AgentController.cs       POST /api/agent
client/                          Vite + React UI, logs in with @tidecloak/js (DPoP)
vendor/tidecloak-js/             @tidecloak/js 0.12.15 built from branch main-asgard-merge
                                 (commit fd6c41f or later, which answers the delegation challenge)
```

## How it works

| Action | Path |
|---|---|
| Save note | browser -> `POST /api/notes` -> `Lock()` under policy `tide-notes-v1` -> store ciphertext |
| Open / list notes | `GET /api/notes` -> one batch `Unlock()` for the owner's notes -> plaintext in the response only |
| Agent chat | `POST /api/agent` -> Claude picks a tool -> tool runs as the owner -> `Lock`/`Unlock` as needed |

- **Authorization is Tide's, not the app's.** The policy uses `SimpleTagBasedDecryption:1` with the
  tag `note`. A caller needs the realm roles `_tide_note.encrypt` to lock and `_tide_note.decrypt` to
  unlock. The model cannot grant itself those roles or bypass them.
- **Owner scoping is the app's.** The store filters every query by the `sub` claim from the verified
  token. The agent never receives an owner id from the model. A stolen ciphertext still needs a
  caller with the decrypt role, and the store will not return another owner's row.
- **Approvals.** Lock and unlock endpoints carry `[RequireExchangeApproval(ApprovalRequirement.TideEnabled)]`.
  The agent runs inside that same request, so one approval covers all its tool calls.
- **Prompt injection.** Note text is untrusted. The agent has no delete or export tool, its tools
  accept only the owner's data, search returns at most 10 results, and the system prompt tells the
  model to treat note text as data. This limits the damage; it does not prevent every injection, so
  don't give the agent tools with wider reach than this.

## Setup

You need: .NET 10 SDK, Node.js 18+, a running TideCloak with IGA enabled, and Ollama with `qwen2.5:7b` on 127.0.0.1:11434. No cloud API key is used.

### 1. Licence and realm (you do this, not the agent)

Tide realm setup needs a licence email and acceptance of the Terms at https://tide.org/legal. Those
are decisions for the person who owns the deployment. Follow the realm steps in
`tide-agent-pack/sources/asgard-sdk/GETTING_STARTED.md` (section "Prerequisites").

### 2. TideCloak clients and adapter configs

1. Create a **confidential** backend client. Download its adapter config. Replace the `Keycloak`
   object in `server/TideNotes.Server/appsettings.json`. Keep the `Agent` and `Notes` sections.
2. Create a **public** client named `browser-login-page`. Allow redirect URI and web origin
   `http://localhost:3000`. Download its adapter config to replace `client/tidecloak.json`.
3. Set `Keycloak:vendorId` to the realm's vendor id (it appears in the adapter config).
4. Add `127.0.0.1 {realm}.client.localhost` to `/etc/hosts`. Asgard reaches TideCloak's mTLS
   vhost there.
5. Create realm roles `_tide_note.encrypt` and `_tide_note.decrypt`, and assign them to the users
   who should use notes. Without them, every lock and unlock is refused.
6. Approve the backend's certificate request and the notes policy change request in TideCloak when
   prompted. Until then the API answers `503` or `202`.

### 3. Run

```bash
ollama pull qwen2.5:7b                 # local model; server on 127.0.0.1:11434
cd client && npm install && npx vite build && cd ..
dotnet run --project server/TideNotes.Server
```

Open http://localhost:3000 and log in. Model: `Agent:Model` in `appsettings.json`, default
`qwen2.5:7b` (served by Ollama at `Agent:BaseUrl`).

## Verification status

| Check | Result |
|---|---|
| `dotnet build` (Asgard 0.1.1, Anthropic 13.14.0) | passes, 0 warnings |
| Client `vite build` against the delegation-capable tidecloak-js | passes |
| Server boots and serves the page | yes (placeholder config) |
| Unauthenticated API call | returns 500, not 401, **with placeholder config**: Asgard rejects the empty `jwk` key set at startup. A real adapter export fixes it. |
| Lock / unlock against a real realm | **not run**: no TideCloak, ORKs or realm licence here |
| Agent tool loop against local Ollama (qwen2.5:7b) | tool calling checked directly against Ollama; full agent run **not run** (needs a logged-in user) |
| Policy approval and delegation flow in a browser | **not run** |

Run the checks in the last three rows before you trust the app with real data.

## Limits

- **Storage** is a JSON file (`Notes:DataFile`). It rewrites the whole file on each change. Replace it
  for production.
- **List and search decrypt every note** the owner has, in one Tide call. The list is capped at 200
  notes. Past that, the rest are not shown until you add paging.
- **Titles are encrypted too**, so the list cannot show titles without an unlock. That is why the list
  decrypts.
- **Dev defaults**: `RequireHttpsMetadata = false` and `http://localhost`. Turn on HTTPS for anything
  beyond local use.
- Asgard is early access (the pack's `GAP-075`). The NuGet 0.1.1 package is the new API. Use 0.1.1,
  not 0.1.0.
