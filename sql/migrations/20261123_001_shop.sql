-- Shop runtime tables. MySQL 5.7 compatible and safe to re-run.
CREATE TABLE IF NOT EXISTS `player_shop_product_state` (
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `period_start_utc` datetime(6) NULL COMMENT '当前限购周期起点（UTC）',
  `period_purchase_count` int unsigned NOT NULL DEFAULT 0 COMMENT '当前周期已购数量',
  `lifetime_purchase_count` bigint unsigned NOT NULL DEFAULT 0 COMMENT '终身已购数量',
  `last_purchase_at` datetime(6) NULL COMMENT '最后购买时间',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '更新时间',
  PRIMARY KEY (`player_id`,`product_id`),
  KEY `idx_shop_product_state_product` (`product_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='玩家商店商品限购状态';

CREATE TABLE IF NOT EXISTS `player_shop_purchase_operation` (
  `id` bigint NOT NULL COMMENT '操作记录ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端请求幂等ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `purchase_count` int unsigned NOT NULL COMMENT '购买数量',
  `request_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '请求参数哈希',
  `result_status` int NOT NULL DEFAULT -1 COMMENT '-1处理中，其他值为业务结果码',
  `purchase_id` bigint NOT NULL DEFAULT 0 COMMENT '成功后关联的购买流水ID',
  `response_json` longtext NOT NULL COMMENT '幂等响应快照',
  `created_at` datetime(6) NOT NULL COMMENT '操作创建时间',
  `completed_at` datetime(6) NULL COMMENT '操作完成时间',
  `expires_at` datetime(6) NOT NULL COMMENT '幂等记录过期时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_shop_purchase_operation` (`player_id`,`operation_id`),
  KEY `idx_shop_purchase_operation_expire` (`expires_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='商店购买请求幂等操作';

CREATE TABLE IF NOT EXISTS `player_shop_purchase_record` (
  `id` bigint NOT NULL COMMENT '购买流水ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `operation_id` char(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '客户端请求幂等ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `purchase_count` int unsigned NOT NULL COMMENT '购买数量',
  `shop_type` tinyint unsigned NOT NULL COMMENT '购买时商店类型快照',
  `pay_type` tinyint unsigned NOT NULL COMMENT '购买时支付类型快照',
  `cost_item_id` int NOT NULL DEFAULT 0 COMMENT '消耗道具ID快照',
  `cost_quantity` bigint unsigned NOT NULL DEFAULT 0 COMMENT '实际消耗数量',
  `payment_order_id` bigint NOT NULL DEFAULT 0 COMMENT '充值订单ID，非充值商品为0',
  `reward_json` longtext NOT NULL COMMENT '实际发放奖励快照',
  `purchased_at` datetime(6) NOT NULL COMMENT '购买完成时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_shop_purchase_record_operation` (`player_id`,`operation_id`),
  KEY `idx_shop_purchase_record_player` (`player_id`,`purchased_at`),
  KEY `idx_shop_purchase_record_product` (`product_id`,`purchased_at`),
  KEY `idx_shop_purchase_record_payment` (`payment_order_id`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='商店购买永久流水';

CREATE TABLE IF NOT EXISTS `shop_payment_order` (
  `id` bigint NOT NULL COMMENT '充值订单ID',
  `player_id` bigint NOT NULL COMMENT '玩家ID',
  `product_id` int NOT NULL COMMENT 'Shop配置ID',
  `payment_product_key` varchar(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '充值商品业务键',
  `channel` varchar(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '支付渠道',
  `external_product_id` varchar(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL COMMENT '渠道商品ID',
  `provider_order_id` varchar(128) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '渠道订单号',
  `receipt_hash` char(64) CHARACTER SET ascii COLLATE ascii_bin NULL COMMENT '支付凭据哈希',
  `status` tinyint unsigned NOT NULL DEFAULT 0 COMMENT '0待支付1验签中2已支付3已发货4失败5退款',
  `amount_minor` bigint unsigned NOT NULL DEFAULT 0 COMMENT '支付金额最小货币单位',
  `currency_code` char(3) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT '' COMMENT 'ISO 4217货币代码',
  `reward_json` longtext NOT NULL COMMENT '订单奖励快照',
  `created_at` datetime(6) NOT NULL COMMENT '创建时间',
  `paid_at` datetime(6) NULL COMMENT '支付完成时间',
  `granted_at` datetime(6) NULL COMMENT '发货完成时间',
  `updated_at` datetime(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6) COMMENT '更新时间',
  PRIMARY KEY (`id`),
  UNIQUE KEY `uk_shop_payment_provider_order` (`channel`,`provider_order_id`),
  KEY `idx_shop_payment_player` (`player_id`,`created_at`),
  KEY `idx_shop_payment_status` (`status`,`updated_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='商店充值订单';
