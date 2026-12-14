-- Store atlas prompt acknowledgement with its owning business row, then remove the red-dot state table.
SET @atlas_seen_version_exists = EXISTS (
  SELECT 1 FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player_monster_atlas' AND COLUMN_NAME = 'seen_version'
);
SET @atlas_seen_version_ddl = IF(
  @atlas_seen_version_exists,
  'SELECT 1',
  'ALTER TABLE `player_monster_atlas` ADD COLUMN `seen_version` bigint NOT NULL DEFAULT 0 COMMENT ''已查看的图鉴提示版本'' AFTER `unlocked_at`'
);
PREPARE atlas_seen_version_stmt FROM @atlas_seen_version_ddl;
EXECUTE atlas_seen_version_stmt;
DEALLOCATE PREPARE atlas_seen_version_stmt;

-- Existing atlas entries predate the new prompt field and should remain acknowledged.
SET @atlas_seen_version_backfill = IF(@atlas_seen_version_exists,
  'SELECT 1',
  'UPDATE `player_monster_atlas` SET `seen_version`=1'
);
PREPARE atlas_seen_version_backfill_stmt FROM @atlas_seen_version_backfill;
EXECUTE atlas_seen_version_backfill_stmt;
DEALLOCATE PREPARE atlas_seen_version_backfill_stmt;

SET @atlas_seen_migration = IF(
  EXISTS (
    SELECT 1 FROM information_schema.TABLES
    WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'playerreddot'
  ),
  'UPDATE `player_monster_atlas` a JOIN `playerreddot` r ON r.`playerId`=a.`player_id` AND r.`nodeId`=4001 AND r.`instanceId`=a.`atlas_id` SET a.`seen_version`=IF(r.`isActive`=0,GREATEST(r.`seenVersion`,1),r.`seenVersion`)',
  'SELECT 1'
);
PREPARE atlas_seen_migration_stmt FROM @atlas_seen_migration;
EXECUTE atlas_seen_migration_stmt;
DEALLOCATE PREPARE atlas_seen_migration_stmt;

DROP TABLE IF EXISTS `playerreddot`;
