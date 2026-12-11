-- Apply to the game database before running the new retention worker.
-- Both older and new operations are cleaned up by creation time.
SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_battle_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_battle_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_chapter_sweep_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_chapter_sweep_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_item_use_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_item_use_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_equipment_decompose_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_equipment_decompose_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_gem_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_gem_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_skill_upgrade_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_skill_upgrade_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_trap_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_trap_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_character_starup_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_character_starup_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

SET @retention_ddl = IF(
  EXISTS(SELECT 1 FROM information_schema.STATISTICS WHERE TABLE_SCHEMA=DATABASE()
         AND TABLE_NAME='player_talent_operation' AND INDEX_NAME='idx_operation_created_at'),
  'SELECT 1',
  'ALTER TABLE `player_talent_operation` ADD KEY `idx_operation_created_at` (`created_at`), ALGORITHM=INPLACE, LOCK=NONE'
);
PREPARE retention_stmt FROM @retention_ddl;
EXECUTE retention_stmt;
DEALLOCATE PREPARE retention_stmt;

CREATE TABLE IF NOT EXISTS `mail_purged_source` (
  `toPlayerId` bigint NOT NULL,
  `sourceType` int NOT NULL,
  `sourceKey` varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  `mailId` bigint NOT NULL,
  `payloadHash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
  PRIMARY KEY (`toPlayerId`,`sourceType`,`sourceKey`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='已清理邮件的来源去重凭据';
