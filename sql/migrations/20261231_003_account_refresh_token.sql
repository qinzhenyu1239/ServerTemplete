-- 在目标账号库（zombie_auth）上执行。
-- 账号免登录凭据，每个账号仅保留最近一次登录的凭据摘要。
SET @refresh_ddl = (SELECT CASE
  WHEN COUNT(*) = 0 THEN 'ALTER TABLE `account` ADD COLUMN refresh_token_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL DEFAULT NULL COMMENT ''免登录凭据的 SHA-256 摘要'' AFTER uchannel'
  WHEN MAX(data_type = 'char' AND character_maximum_length = 64 AND collation_name = 'ascii_bin' AND is_nullable = 'YES' AND column_default IS NULL) = 1 THEN 'SELECT 1'
  ELSE 'ALTER TABLE `account` MODIFY COLUMN refresh_token_hash CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NULL DEFAULT NULL COMMENT ''免登录凭据的 SHA-256 摘要'' AFTER uchannel'
  END FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'account' AND column_name = 'refresh_token_hash');
PREPARE refresh_stmt FROM @refresh_ddl;
EXECUTE refresh_stmt;
DEALLOCATE PREPARE refresh_stmt;

SET @refresh_ddl = (SELECT CASE
  WHEN COUNT(*) = 0 THEN 'ALTER TABLE `account` ADD COLUMN refresh_token_expire_at DATETIME NULL DEFAULT NULL COMMENT ''免登录凭据到期时间（UTC）'' AFTER refresh_token_hash'
  WHEN MAX(data_type = 'datetime' AND datetime_precision = 0 AND is_nullable = 'YES' AND column_default IS NULL) = 1 THEN 'SELECT 1'
  ELSE 'ALTER TABLE `account` MODIFY COLUMN refresh_token_expire_at DATETIME NULL DEFAULT NULL COMMENT ''免登录凭据到期时间（UTC）'' AFTER refresh_token_hash'
  END FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'account' AND column_name = 'refresh_token_expire_at');
PREPARE refresh_stmt FROM @refresh_ddl;
EXECUTE refresh_stmt;
DEALLOCATE PREPARE refresh_stmt;
