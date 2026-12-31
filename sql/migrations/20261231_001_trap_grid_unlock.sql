-- NULL 表示升级前的布局。首次修改布局或购买格子时，保留原来已占用的格子。
SET @grid_upgrade = (
  SELECT CASE
    WHEN COUNT(*) = 0 THEN 'ALTER TABLE `player_trap_layout` ADD COLUMN `unlocked_cell_ids_json` longtext NULL COMMENT ''额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格'' AFTER `placements_json`'
    WHEN MAX(DATA_TYPE) <> 'longtext' OR MAX(IS_NULLABLE) <> 'YES' OR MAX(ORDINAL_POSITION) <> 3 OR
         MAX(COLUMN_COMMENT) <> '额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格'
      THEN 'ALTER TABLE `player_trap_layout` MODIFY COLUMN `unlocked_cell_ids_json` longtext NULL COMMENT ''额外已解锁的 TrapGrid.ID 列表，NULL 继承旧布局占格'' AFTER `placements_json`'
    ELSE 'SELECT 1' END
  FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_trap_layout' AND column_name='unlocked_cell_ids_json'
);
PREPARE grid_upgrade FROM @grid_upgrade;
EXECUTE grid_upgrade;
DEALLOCATE PREPARE grid_upgrade;

SET @grid_upgrade = (
  SELECT IF(COUNT(*) = 2, 'SELECT 1',
    'ALTER TABLE `player_trap_operation` MODIFY COLUMN `trap_id` int NOT NULL COMMENT ''陷阱 ID，操作 3 为 TrapGrid.ID'', MODIFY COLUMN `operation_type` tinyint unsigned NOT NULL COMMENT ''1解锁陷阱，2升级陷阱，3解锁上阵格子''')
  FROM information_schema.columns
  WHERE table_schema=DATABASE() AND table_name='player_trap_operation' AND
    ((column_name='trap_id' AND column_comment='陷阱 ID，操作 3 为 TrapGrid.ID') OR
     (column_name='operation_type' AND column_comment='1解锁陷阱，2升级陷阱，3解锁上阵格子'))
);
PREPARE grid_upgrade FROM @grid_upgrade;
EXECUTE grid_upgrade;
DEALLOCATE PREPARE grid_upgrade;
