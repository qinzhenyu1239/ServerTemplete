-- Select the game database before running. Existing history has no inferred balances.

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_battle` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''主线开战实际体力扣除快照'' AFTER `stamina_cost`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='主线开战实际体力扣除快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_battle` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''主线开战实际体力扣除快照'' AFTER `stamina_cost`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_battle'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''购买扣费快照（发奖前）'' AFTER `cost_quantity`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='购买扣费快照（发奖前）' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''购买扣费快照（发奖前）'' AFTER `cost_quantity`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_shop_purchase_record'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='gem_instances_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` ADD COLUMN `gem_instances_json` longtext NULL COMMENT ''实际获得的宝石实例快照'' AFTER `reward_json`'
    WHEN COUNT(CASE WHEN column_name='gem_instances_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='实际获得的宝石实例快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_shop_purchase_record` MODIFY COLUMN `gem_instances_json` longtext NULL COMMENT ''实际获得的宝石实例快照'' AFTER `reward_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_shop_purchase_record'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_skill_upgrade_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''技能升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='技能升级实际材料扣除快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_skill_upgrade_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''技能升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_skill_upgrade_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_trap_operation` ADD COLUMN `item_changes_json` longtext NULL COMMENT ''陷阱解锁或升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    WHEN COUNT(CASE WHEN column_name='item_changes_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='陷阱解锁或升级实际材料扣除快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player_trap_operation` MODIFY COLUMN `item_changes_json` longtext NULL COMMENT ''陷阱解锁或升级实际材料扣除快照'' AFTER `cost_snapshot_json`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_trap_operation'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='initial_items_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `player` ADD COLUMN `initial_items_json` longtext NULL COMMENT ''创建角色时的普通道具及宝石实例快照'''
    WHEN COUNT(CASE WHEN column_name='initial_items_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='创建角色时的普通道具及宝石实例快照' THEN 1 END) = 0
      THEN 'ALTER TABLE `player` MODIFY COLUMN `initial_items_json` longtext NULL COMMENT ''创建角色时的普通道具及宝石实例快照'''
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;

SET @snapshot_ddl = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'SELECT 1'
    WHEN COUNT(CASE WHEN column_name='claim_snapshot_json' THEN 1 END) = 0
      THEN 'ALTER TABLE `mailmessage` ADD COLUMN `claim_snapshot_json` longtext NULL COMMENT ''逐次领取的实际奖励、宝石实例与溢出明细'' AFTER `claimTime`'
    WHEN COUNT(CASE WHEN column_name='claim_snapshot_json' AND data_type='longtext'
                   AND is_nullable='YES' AND column_comment='逐次领取的实际奖励、宝石实例与溢出明细' THEN 1 END) = 0
      THEN 'ALTER TABLE `mailmessage` MODIFY COLUMN `claim_snapshot_json` longtext NULL COMMENT ''逐次领取的实际奖励、宝石实例与溢出明细'' AFTER `claimTime`'
    ELSE 'SELECT 1'
  END FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='mailmessage'
);
PREPARE snapshot_stmt FROM @snapshot_ddl;
EXECUTE snapshot_stmt;
DEALLOCATE PREPARE snapshot_stmt;
