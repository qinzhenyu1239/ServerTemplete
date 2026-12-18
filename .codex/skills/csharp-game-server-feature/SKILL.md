---
name: csharp-game-server-feature
description: Implement or refactor CSharpGameServer backend features with the mandatory Controller → Module → GM Manager → Entity/Component or database flow. Use for new server protocols, HTTP/TCP endpoints, gameplay features, authentication flows, SqlSugar/MySQL operations, configuration tables, rewards, inventory, account, player, or server-discovery changes in D:\CSharpGameServer. Also use for GameAdmin (游戏管理后台) and its integration with the game server.
---

# CSharpGameServer Feature Development

Use `D:\CSharpGameServer` unless the user overrides it.

For game administration (服务器后台、管理后台、GM 后台), use `D:\GameAdmin\GameAdmin` as the GameAdmin solution root. Start with `README.md` and `GameAdmin.sln`. The .NET 8 Blazor app lives in `GameAdmin\`, with tests in `GameAdmin.Tests\`. Follow its existing Components, Controllers, Services and Data conventions. Apply the server workflow below to CSharpGameServer changes only. When a shared API changes, check both projects for compatibility.

Before designing or editing, read [references/architecture.md](references/architecture.md) completely.

For shared Luban JSON, private CSV preload, module initialization, derived configuration indexes, version checks, or hot reload, also follow [csharp-config-initialization](../csharp-config-initialization/SKILL.md).

## Database schema change rule

For every persisted database schema change—including adding, removing, renaming, or changing a column, table, index, or constraint—**edit `sql/zombie_game.sql` first**. Update the `CREATE TABLE` definition and include the matching idempotent upgrade SQL in the same file. Running `zombie_game.sql` alone must converge to the current schema on both fresh and existing databases. Follow the canonical SQL and verification rules in [database-schema-sync](../database-schema-sync/SKILL.md).

After updating the canonical schema:

1. Add an idempotent, forward-only migration under `sql/migrations/` for databases that already exist. Target the selected database safely (prefer `DATABASE()`); do not reset player data or run migrations against a live database unless explicitly asked.
2. Update the matching `Game/Datas/DbEntities` model and any code that reads or writes the field.
3. If another bootstrap SQL file is used for fresh installs, synchronize it after `zombie_game.sql`; it does not replace the canonical schema update.
4. Verify the entity, canonical schema, and migration agree on the column name, SQL type, nullability, default, and ordering where relevant.

## Mandatory workflow

1. Trace one analogous feature from message/HTTP route through Controller, Module, `GM_*Mgr`, Entity/Component, persistence/configuration, initialization, and tests.
2. Write down ownership before editing:
   - Controller: decode transport/protocol input and call exactly one Module method.
   - Module: validate request/session/player/configuration, orchestrate managers, and assemble protocol/HTTP responses.
   - `GM_*Mgr`: own reusable domain behavior, concurrency, mutable state, persistence, transactions, cryptography, and external side effects.
   - Entity/Component: own bounded in-memory account or online-player state.
3. Implement the complete call chain. Do not skip a layer by putting its work in another layer.
4. Register protocol metadata, HTTP routes, configuration preload, and Module/Manager initialization in the correct server role.
5. Preserve command numbers, request IDs, route tags, response formats, and client compatibility unless explicitly changed.
6. For authentication-triggered business operations, run them only after authentication succeeds. Keep the mutation transactional and idempotent, and return an explicit response field that distinguishes "changed now" from "already complete" so the client does not infer it from a later query.
7. For retryable writes, persist the operation ID with the result. Replaying the same ID and payload must return the stored result; reusing it for another payload must fail as a conflict. Do not rely on process memory for reconnect recovery.
8. Build with `.NET 8`, start the affected server role, and exercise the changed endpoint or protocol.
9. For every Manager query/read path, also apply the `csharp-manager-cache-first` skill before implementation and during review.

## Non-negotiable boundaries

- Never put parameter/business validation, token decisions, SQL, configuration transformation, or state changes in a Controller.
- Never parse raw HTTP/TCP wire formats in a Module or Manager. HTTP Controllers decode standard message headers/protobuf; TCP decoding stays in the framework dispatcher.
- Never put SqlSugar queries, inserts, updates, locks, transactions, HMAC/session state, or external notifications in a Module.
- Never return transport concerns from a Manager when a domain result lets the Module assemble the response.
- Never pass `Req*`/`Res*` protocol messages across a business Manager boundary. Map requests to primitives or domain commands in the Module, and map domain results to responses in the Module.
- Put reusable commands, status enums, and multi-field Manager results in `Game/Core/GM_Feature/FeatureDefinitions.cs`. Prefer one domain result over `bool` plus multiple `out` parameters.
- Keep `Game/Core/Caches` empty. Do not create Cache, Repository, DAO, Storage, or persistence-gateway layers.
- Do not reintroduce `BaseCacheSerivce`.
- Put account-stage memory in `GM_AccountEntity`; put online gameplay memory in `GM_PlayerEntity` components.
- Manager reads are cache-first by default: while holding the owning player-operation lock, read online state from the appropriate `GM_PlayerEntity` component. If that component is not loaded, only its owning Manager may load it once from MySQL and populate the component.
- Offline reads may fall back to MySQL. Cross-domain reads must call the owning `GM_*Mgr`; never duplicate another domain's SQL merely to fill a response.
- Database row locks, uniqueness constraints, and conditional updates remain authoritative for writes. Synchronize or invalidate affected components only after commit; on rollback, invalidate any cache whose consistency is uncertain.
- Keep history/log/stream data in the database unless bounded online state is explicitly required.
- Use one `SqlSugarClient` and one transaction for an atomic workflow; check affected-row counts and update components only after commit.
- Put process-local and database concurrency guards in the owning `GM_*Mgr`; database uniqueness/conditional updates remain the cross-process authority.
- Use `ExcelUtils` for CSV data. Do not introduce a second configuration provider/cache.
- Do not create an empty `GM_*Mgr` for a presentation-only, read-only configuration endpoint; use Controller → Module → `ExcelUtils`. Stateful or reusable domain features must use the full chain.

## Completion gate

Do not report completion until:

- Every database schema change was made in `sql/zombie_game.sql` first, with existing-install migrations and matching entity definitions kept in sync.
- Controllers only decode and route.
- Modules contain request-facing validation and response assembly, but no SQL or raw-wire parsing.
- Managers contain domain state, concurrency, persistence, transactions, and external side effects.
- Manager public business methods accept domain inputs and return entities, scalars, or domain results rather than protocol messages or bundles of `out` parameters.
- Entity/component synchronization occurs after successful persistence.
- Every Manager query has been checked against `csharp-manager-cache-first`: repeated online reads do not repeat SQL, invalidated components load once, offline reads fall back correctly, and cross-domain data comes from the owning Manager.
- No legacy bypass path reaches the same feature outside the new chain.
- `dotnet build GameServer/GameServer.csproj --no-restore` succeeds.
- The affected role starts and the changed route/protocol is exercised.

If client work is required, use the TowerDefence client at `D:\Zombie_Client\TowerDefence` as the authoritative implementation and follow its local UI/network conventions.
