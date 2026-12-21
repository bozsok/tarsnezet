CREATE TABLE tarsnezet_signaling (
    id TINYINT UNSIGNED PRIMARY KEY,
    payload MEDIUMTEXT NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

INSERT INTO tarsnezet_signaling (id, payload) VALUES (1, '{}');

CREATE TABLE IF NOT EXISTS tarsnezet_video_chunks (
    request_id VARCHAR(32) NOT NULL,
    seq INT UNSIGNED NOT NULL,
    frame MEDIUMTEXT NOT NULL,
    key_start TINYINT(1) NOT NULL DEFAULT 0,
    expires_at INT UNSIGNED NOT NULL,
    PRIMARY KEY (request_id, seq),
    INDEX idx_tarsnezet_video_expires (expires_at)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
