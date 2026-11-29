using OlympusPlus.Database;

namespace OlympusPlus.BattlePass;

public sealed class BattlePassTables : IOlympusTable
{
    public string Name => "olympus_battlepass";

    public string CreateStatement => """
        CREATE TABLE IF NOT EXISTS `olympus_battlepass_seasons` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `name` VARCHAR(64) NOT NULL DEFAULT '',
            `description` VARCHAR(255) NOT NULL DEFAULT '',
            `starts_at` INT NOT NULL DEFAULT 0,
            `ends_at` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_battlepass_tiers` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `season_id` INT NOT NULL,
            `level` INT NOT NULL,
            `premium` TINYINT(1) NOT NULL DEFAULT 0,
            `xp_required` INT NOT NULL DEFAULT 0,
            `reward_type` VARCHAR(16) NOT NULL DEFAULT 'credits',
            `amount` INT NOT NULL DEFAULT 1,
            `points_type` INT NOT NULL DEFAULT 0,
            `data` VARCHAR(64) NOT NULL DEFAULT '' COMMENT 'badge code, or furniture name or id',
            PRIMARY KEY (`id`),
            UNIQUE KEY `season_slot` (`season_id`, `level`, `premium`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_battlepass_tasks` (
            `id` INT NOT NULL AUTO_INCREMENT,
            `season_id` INT NOT NULL,
            `type` VARCHAR(32) NOT NULL DEFAULT 'chat',
            `title` VARCHAR(64) NOT NULL DEFAULT '',
            `description` VARCHAR(255) NOT NULL DEFAULT '',
            `levels` VARCHAR(512) NOT NULL DEFAULT '' COMMENT 'goal:points pairs split by ;',
            `sort_order` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`id`),
            KEY `season` (`season_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_battlepass_users` (
            `user_id` INT NOT NULL,
            `season_id` INT NOT NULL,
            `login_days` INT NOT NULL DEFAULT 0,
            `last_login_day` INT NOT NULL DEFAULT 0,
            `online_seconds` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`user_id`, `season_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_battlepass_progress` (
            `user_id` INT NOT NULL,
            `task_id` INT NOT NULL,
            `progress` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`user_id`, `task_id`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        CREATE TABLE IF NOT EXISTS `olympus_battlepass_claims` (
            `user_id` INT NOT NULL,
            `season_id` INT NOT NULL,
            `level` INT NOT NULL,
            `premium` TINYINT(1) NOT NULL DEFAULT 0,
            `claimed_at` INT NOT NULL DEFAULT 0,
            PRIMARY KEY (`user_id`, `season_id`, `level`, `premium`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;

        -- The example season comes with rewards and tasks only on the start that creates it.
        INSERT INTO `olympus_battlepass_seasons` (name, description, starts_at, ends_at)
        SELECT 'Season 1', 'Play, chat and explore to level up and claim rewards.', UNIX_TIMESTAMP(), UNIX_TIMESTAMP() + 30 * 86400
        FROM DUAL WHERE NOT EXISTS (SELECT 1 FROM `olympus_battlepass_seasons`);

        INSERT INTO `olympus_battlepass_tiers` (season_id, level, premium, xp_required, reward_type, amount, points_type, data)
        SELECT s.id, t.level, t.premium, t.xp, t.type, t.amount, t.points_type, '' FROM (
            SELECT 1 AS level, 0 AS premium, 100 AS xp, 'credits' AS type, 100 AS amount, 0 AS points_type UNION ALL
            SELECT 1, 1, 100, 'points', 5, 5 UNION ALL
            SELECT 2, 0, 250, 'pixels', 100, 0 UNION ALL
            SELECT 2, 1, 250, 'credits', 250, 0 UNION ALL
            SELECT 3, 0, 500, 'credits', 200, 0 UNION ALL
            SELECT 3, 1, 500, 'points', 10, 5 UNION ALL
            SELECT 4, 0, 800, 'pixels', 250, 0 UNION ALL
            SELECT 4, 1, 800, 'credits', 500, 0 UNION ALL
            SELECT 5, 0, 1200, 'credits', 500, 0 UNION ALL
            SELECT 5, 1, 1200, 'points', 25, 5
        ) t JOIN (SELECT id FROM `olympus_battlepass_seasons` ORDER BY id LIMIT 1) s
        WHERE NOT EXISTS (SELECT 1 FROM `olympus_battlepass_tiers`)
            AND (SELECT COUNT(*) FROM `olympus_battlepass_seasons` WHERE starts_at >= UNIX_TIMESTAMP() - 60) = 1;

        INSERT INTO `olympus_battlepass_tasks` (season_id, type, title, description, levels, sort_order)
        SELECT s.id, t.type, t.title, t.description, t.levels, t.sort_order FROM (
            SELECT 'chat' AS type, 'Chatterbox' AS title, 'Say something in a room.' AS description, '10:25;50:50;200:100' AS levels, 0 AS sort_order UNION ALL
            SELECT 'visit_rooms', 'Explorer', 'Visit different rooms.', '3:25;10:50;25:100', 1 UNION ALL
            SELECT 'wave', 'Friendly wave', 'Wave in a room.', '5:20;20:40', 2 UNION ALL
            SELECT 'dance', 'Dance floor', 'Dance in a room.', '5:20;20:40', 3 UNION ALL
            SELECT 'respect', 'Show respect', 'Give respect to other players.', '3:30;10:60', 4 UNION ALL
            SELECT 'login_days', 'Daily visitor', 'Log in on different days.', '3:50;7:100;14:200', 5 UNION ALL
            SELECT 'online_time', 'Hang out', 'Spend time in the hotel.', '60:50;300:100;900:200', 6
        ) t JOIN (SELECT id FROM `olympus_battlepass_seasons` ORDER BY id LIMIT 1) s
        WHERE NOT EXISTS (SELECT 1 FROM `olympus_battlepass_tasks`)
            AND (SELECT COUNT(*) FROM `olympus_battlepass_seasons` WHERE starts_at >= UNIX_TIMESTAMP() - 60) = 1
        """;
}
