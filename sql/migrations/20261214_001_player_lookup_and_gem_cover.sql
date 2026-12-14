USE `zombie_game`;

-- 登录按账号找角色。宝石索引保留原前缀，InnoDB 二级索引已包含主键 id。
SELECT COUNT(*), GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX),
       MIN(NON_UNIQUE = 1 AND INDEX_TYPE = 'BTREE' AND SUB_PART IS NULL AND COLLATION = 'A')
INTO @idx_parts, @idx_columns, @idx_valid
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player' AND INDEX_NAME = 'idx_player_account_id';
SET @lookup_ddl = IF(@idx_parts = 1 AND @idx_columns = 'accountId' AND @idx_valid = 1,
    'SELECT 1',
    CONCAT('ALTER TABLE `player` ',
           IF(@idx_parts > 0, 'DROP INDEX `idx_player_account_id`, ', ''),
           'ADD INDEX `idx_player_account_id` (`accountId`), ALGORITHM=INPLACE, LOCK=NONE'));
PREPARE lookup_stmt FROM @lookup_ddl;
EXECUTE lookup_stmt;
DEALLOCATE PREPARE lookup_stmt;

SELECT COUNT(*), GROUP_CONCAT(COLUMN_NAME ORDER BY SEQ_IN_INDEX),
       MIN(NON_UNIQUE = 1 AND INDEX_TYPE = 'BTREE' AND SUB_PART IS NULL AND COLLATION = 'A')
INTO @idx_parts, @idx_columns, @idx_valid
FROM information_schema.STATISTICS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'player_item' AND INDEX_NAME = 'idx_player_item_affix';
SET @lookup_ddl = IF(@idx_parts = 4 AND @idx_columns = 'player_id,affix_id,item_id,quantity' AND @idx_valid = 1,
    'SELECT 1',
    CONCAT('ALTER TABLE `player_item` ',
           IF(@idx_parts > 0, 'DROP INDEX `idx_player_item_affix`, ', ''),
           'ADD INDEX `idx_player_item_affix` (`player_id`,`affix_id`,`item_id`,`quantity`), ALGORITHM=INPLACE, LOCK=NONE'));
PREPARE lookup_stmt FROM @lookup_ddl;
EXECUTE lookup_stmt;
DEALLOCATE PREPARE lookup_stmt;
