-- 仅在目标 MySQL 实例有足够内存时单独执行。此设置影响整个实例，包括其他数据库。
-- 已在 MySQL 26.10 验证。运行前记录当前值和持久化配置，便于回退。
SELECT @@port, @@datadir, @@GLOBAL.innodb_buffer_pool_size;
SELECT VARIABLE_VALUE FROM performance_schema.persisted_variables
WHERE VARIABLE_NAME = 'innodb_buffer_pool_size';

SET PERSIST innodb_buffer_pool_size = 2147483648;

-- 在线调整可能异步完成。完成后复查实际大小及状态。
SELECT @@GLOBAL.innodb_buffer_pool_size;
SHOW GLOBAL STATUS LIKE 'Innodb_buffer_pool_resize_status%';
SELECT VARIABLE_VALUE FROM performance_schema.persisted_variables
WHERE VARIABLE_NAME = 'innodb_buffer_pool_size';

-- 本机原值为 128 MiB，且原先没有持久化覆盖。仅在原配置相同时使用以下回退。
-- RESET PERSIST IF EXISTS innodb_buffer_pool_size;
-- SET GLOBAL innodb_buffer_pool_size = 134217728;
-- 如果原来已有持久化覆盖，改用 SET PERSIST 恢复记录的原值。
