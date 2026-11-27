-- Add the daily stamina-grant marker used by Player_item.
-- Apply to the selected game database; safe to run repeatedly.
SET @sql = IF(
  EXISTS(
    SELECT 1 FROM information_schema.columns
    WHERE table_schema = DATABASE()
      AND table_name = 'player_item'
      AND column_name = 'last_daily_grant_date'
  ),
  'SELECT 1',
  'ALTER TABLE `player_item` ADD COLUMN `last_daily_grant_date` datetime(6) NULL COMMENT ''上次每日体力赠送判定日期，仅恢复类物品使用'' AFTER `is_on_use`'
);
PREPARE add_daily_grant_date FROM @sql;
EXECUTE add_daily_grant_date;
DEALLOCATE PREPARE add_daily_grant_date;
