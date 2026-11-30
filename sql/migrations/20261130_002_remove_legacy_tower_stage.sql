-- 玩家爬塔进度已迁移到 player_tower_progress，删除旧的单字段进度。
SET @drop_tower_stage = IF(
  EXISTS(
    SELECT 1 FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = DATABASE()
      AND TABLE_NAME = 'player'
      AND COLUMN_NAME = 'towerStage'
  ),
  'ALTER TABLE `player` DROP COLUMN `towerStage`',
  'SELECT 1'
);
PREPARE drop_tower_stage_stmt FROM @drop_tower_stage;
EXECUTE drop_tower_stage_stmt;
DEALLOCATE PREPARE drop_tower_stage_stmt;
