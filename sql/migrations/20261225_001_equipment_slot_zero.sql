USE `zombie_game`;

-- 保留已有强化等级，仅修改新槽位的默认值和等级下限。
SET @slot_ddl = IF(EXISTS(
  SELECT 1 FROM information_schema.COLUMNS
  WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='player_equipment_slot'
    AND COLUMN_NAME='slot_level' AND (COLUMN_DEFAULT IS NULL OR COLUMN_DEFAULT <> '0' OR COLUMN_COMMENT <> '槽位等级：0~100')
), 'ALTER TABLE player_equipment_slot MODIFY COLUMN slot_level TINYINT UNSIGNED NOT NULL DEFAULT 0 COMMENT ''槽位等级：0~100''', 'SELECT 1');
PREPARE slot_stmt FROM @slot_ddl;
EXECUTE slot_stmt;
DEALLOCATE PREPARE slot_stmt;

-- 5.7 不保存 CHECK；仅在存在旧版约束时替换，避免在 5.7 执行 DROP CHECK。
SET @slot_ddl = IF(EXISTS(
  SELECT 1 FROM information_schema.TABLE_CONSTRAINTS
  WHERE CONSTRAINT_SCHEMA=DATABASE() AND TABLE_NAME='player_equipment_slot'
    AND CONSTRAINT_TYPE='CHECK' AND CONSTRAINT_NAME='chk_player_equipment_slot_level'
), 'ALTER TABLE player_equipment_slot DROP CHECK chk_player_equipment_slot_level, ADD CONSTRAINT chk_player_equipment_slot_level_0_100 CHECK (slot_level BETWEEN 0 AND 100)', 'SELECT 1');
PREPARE slot_stmt FROM @slot_ddl;
EXECUTE slot_stmt;
DEALLOCATE PREPARE slot_stmt;

-- MySQL 5.7会忽略CHECK约束，使用触发器确保槽位类型和等级边界真实生效。
DROP TRIGGER IF EXISTS `trg_player_equipment_slot_bi`;
DROP TRIGGER IF EXISTS `trg_player_equipment_slot_bu`;
DROP TRIGGER IF EXISTS `trg_player_equipment_slot_player_ai`;
DELIMITER //
CREATE TRIGGER `trg_player_equipment_slot_bi`
BEFORE INSERT ON `player_equipment_slot`
FOR EACH ROW
BEGIN
  IF NEW.`slot_type` < 1 OR NEW.`slot_type` > 6 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_type must be between 1 and 6';
  END IF;
  IF NEW.`slot_level` > 100 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_level must be between 0 and 100';
  END IF;
END//
CREATE TRIGGER `trg_player_equipment_slot_bu`
BEFORE UPDATE ON `player_equipment_slot`
FOR EACH ROW
BEGIN
  IF NEW.`slot_type` < 1 OR NEW.`slot_type` > 6 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_type must be between 1 and 6';
  END IF;
  IF NEW.`slot_level` > 100 THEN
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'equipment slot_level must be between 0 and 100';
  END IF;
END//
CREATE TRIGGER `trg_player_equipment_slot_player_ai`
AFTER INSERT ON `player`
FOR EACH ROW
BEGIN
  INSERT IGNORE INTO `player_equipment_slot` (`player_id`,`slot_type`) VALUES
    (NEW.`id`,1),(NEW.`id`,2),(NEW.`id`,3),
    (NEW.`id`,4),(NEW.`id`,5),(NEW.`id`,6);
END//
DELIMITER ;

-- 为已有玩家补齐六个装备槽；重复执行不会覆盖槽位等级或已穿戴装备。
INSERT IGNORE INTO `player_equipment_slot` (`player_id`,`slot_type`)
SELECT p.`id`, slot_types.`slot_type`
FROM `player` p
CROSS JOIN (
  SELECT 1 AS `slot_type` UNION ALL SELECT 2 UNION ALL SELECT 3
  UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6
) slot_types;
