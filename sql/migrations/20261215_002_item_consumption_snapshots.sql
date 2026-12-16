-- Apply to the selected game database. NULL means no recorded item change.

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_equipment_decompose_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''分解装备扣除快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='分解装备扣除快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_equipment_decompose_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''分解装备扣除快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_equipment_decompose_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_item_use_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''使用道具扣除快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='使用道具扣除快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_item_use_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''使用道具扣除快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_item_use_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_chapter_sweep_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''关卡扫荡券扣除快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='关卡扫荡券扣除快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_chapter_sweep_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''关卡扫荡券扣除快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_chapter_sweep_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;
