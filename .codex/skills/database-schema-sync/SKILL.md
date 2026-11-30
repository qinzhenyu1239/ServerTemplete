---
name: database-schema-sync
description: Apply database schema changes in CSharpGameServer, regenerate DbEntities with GenDbClass, and adapt server and TowerDefence client business logic to the generated types. Use whenever tables, columns, nullability, signedness, or database entity classes change.
---

# Database Schema Sync

Treat the live local MySQL schema and migrations as the source of truth. `GameServer/src/Game/Datas/DbEntities` is generated output.

## Required workflow

1. Inspect the migration and the affected server and client call paths before changing code.
2. Apply the intended schema change to the local `zombie_auth` or `zombie_game` database.
3. Build `tools/GenDbClass/GenDbClass.csproj`, then run its compiled executable from `tools/GenDbClass/bin/Debug/net8.0` so its relative output path resolves correctly.
4. Review the complete `DbEntities` diff. Do not hand-author, hand-edit, or restore individual generated entity types to make compilation pass.
5. Adapt server repositories, managers, domain models, calculations, and protocol boundaries to the generated signedness, width, and nullability. Use `checked` conversions at narrower boundaries and validate nullable database values before dereferencing them.
6. Keep database storage types out of public protocol models unless the wire value range genuinely changes. When a protocol type must change, update the server message definition and regenerate the server codec and Unity client protocol artifacts with the repository protocol exporter. Do not hand-edit generated protocol files.
7. Update Unity client business logic when the wire contract or validation rules change. Storage-only entity changes generally require no client edit.
8. Build the GenDbClass tool, GameServer, server tests, and affected Unity C# project. Run focused tests for every affected feature.

## Project locations

- Server repository: `D:\CSharpGameServer`
- Entity generator: `D:\CSharpGameServer\tools\GenDbClass`
- Generated entities: `D:\CSharpGameServer\GameServer\src\Game\Datas\DbEntities`
- Unity client: `D:\Zombie_Client\TowerDefence`

Preserve unrelated working-tree changes in both repositories. Database credentials and target databases come from the existing generator configuration. Do not point the generator at another database without explicit user direction.
