-- Apply to the selected game database. NULL means no recorded item change.

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_gem_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''合成消耗的宝石实例及词条快照'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='合成消耗的宝石实例及词条快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_gem_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''合成消耗的宝石实例及词条快照'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_gem_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_sign_in_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''补签实际扣费快照（发奖前）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='补签实际扣费快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_sign_in_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''补签实际扣费快照（发奖前）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_sign_in_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_talent_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''天赋点变动快照（负数扣除，正数返还）'' AFTER `response_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='天赋点变动快照（负数扣除，正数返还）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_talent_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''天赋点变动快照（负数扣除，正数返还）'' AFTER `response_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_talent_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;
