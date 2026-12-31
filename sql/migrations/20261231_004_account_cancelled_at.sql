-- 在目标账号库（zombie_auth）上执行，依赖 20261231_003_account_refresh_token.sql。
-- 逻辑注销保留原账号名及唯一索引。正常、冻结账号的注销时间为空。
SET @cancel_ddl = (SELECT CASE
  WHEN COUNT(*) = 0 THEN 'ALTER TABLE `account` ADD COLUMN cancelled_at DATETIME NULL DEFAULT NULL COMMENT ''账号注销时间（UTC），注销时 status=2'' AFTER refresh_token_expire_at'
  WHEN MAX(data_type = 'datetime' AND datetime_precision = 0 AND is_nullable = 'YES' AND column_default IS NULL
    AND extra = '' AND column_comment = '账号注销时间（UTC），注销时 status=2') = 1 THEN 'SELECT 1'
  ELSE 'ALTER TABLE `account` MODIFY COLUMN cancelled_at DATETIME NULL DEFAULT NULL COMMENT ''账号注销时间（UTC），注销时 status=2'' AFTER refresh_token_expire_at'
  END FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'account' AND column_name = 'cancelled_at');
PREPARE cancel_stmt FROM @cancel_ddl;
EXECUTE cancel_stmt;
DEALLOCATE PREPARE cancel_stmt;
