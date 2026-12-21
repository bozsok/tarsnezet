<?php
declare(strict_types=1);

ini_set('display_errors', '0');
header('Content-Type: application/json; charset=utf-8');
header('Cache-Control: no-store');

function reply(array $result, int $status = 200): never
{
    http_response_code($status);
    echo json_encode($result, JSON_THROW_ON_ERROR | JSON_UNESCAPED_UNICODE | JSON_UNESCAPED_SLASHES);
    exit;
}

if (($_SERVER['REQUEST_METHOD'] ?? '') !== 'POST') {
    header('Allow: POST');
    reply(['ok' => false, 'error' => 'method'], 405);
}

$localFile = PHP_SAPI === 'cli-server' && in_array($_SERVER['REMOTE_ADDR'] ?? '', ['127.0.0.1', '::1'], true)
    ? getenv('TARSNEZET_LOCAL_STATE')
    : false;
if (!$localFile && !in_array(strtolower((string)($_SERVER['HTTPS'] ?? '')), ['on', '1'], true)) {
    reply(['ok' => false, 'error' => 'https'], 403);
}

try {
    $raw = file_get_contents('php://input', false, null, 0, 530001);
    if ($raw === false || strlen($raw) > 530000) {
        reply(['ok' => false, 'error' => 'body'], 400);
    }
    $input = json_decode($raw, true, 8, JSON_THROW_ON_ERROR);
    if (!is_array($input) || (strlen($raw) > 16384 &&
        (($input['action'] ?? '') !== 'relay' || !in_array($input['phase'] ?? '', ['frame', 'live_publish', 'video_push'], true)))) {
        reply(['ok' => false, 'error' => 'body'], 400);
    }
} catch (JsonException) {
    reply(['ok' => false, 'error' => 'body'], 400);
}

try {
    $privateDirectory = dirname(__DIR__, 2) . '/tarsnezet-private';
    $library = __DIR__ . '/Signaling.php';
    if (!is_file($library)) {
        $library = ($localFile ? dirname(__DIR__) : $privateDirectory) . '/Signaling.php';
    }
    require $library;

    if ($localFile) {
        $hash = getenv('TARSNEZET_ENROLLMENT_HASH');
        if (!is_string($hash) || !preg_match('/\A[0-9a-f]{64}\z/', $hash)) {
            throw new RuntimeException('Missing local enrollment hash.');
        }
        $file = fopen($localFile, 'c+b');
        if ($file === false) {
            throw new RuntimeException('Local state cannot be opened.');
        }
        try {
            if (!flock($file, LOCK_EX)) {
                throw new RuntimeException('Local state cannot be locked.');
            }
            $previous = stream_get_contents($file);
            $state = json_decode($previous === '' ? '{}' : $previous, true, 32, JSON_THROW_ON_ERROR);
            $result = Signaling::handle($state, $input, $hash, time(), true, true, true, true);
            $encoded = json_encode($state, JSON_THROW_ON_ERROR);
            if (!rewind($file) || !ftruncate($file, 0) || fwrite($file, $encoded) !== strlen($encoded) || !fflush($file)) {
                throw new RuntimeException('Local state cannot be saved.');
            }
        } finally {
            fclose($file);
        }
    } else {
        $config = [
            'dsn' => getenv('TARSNEZET_DB_DSN'),
            'user' => getenv('TARSNEZET_DB_USER'),
            'password' => getenv('TARSNEZET_DB_PASSWORD'),
            'enrollment_hash' => getenv('TARSNEZET_ENROLLMENT_HASH'),
        ];
        $configuredVariables = count(array_filter($config, static fn ($value): bool => $value !== false));
        if ($configuredVariables === 0) {
            define('TARSNEZET_CONFIG_ACCESS', true);
            $externalConfig = $privateDirectory . '/config.private.php';
            $configPath = @is_file($externalConfig) ? $externalConfig : __DIR__ . '/private/config.private.php';
            $config = require $configPath;
            if (($config['enrollment_hash'] ?? '') === '') {
                reply(['ok' => false, 'error' => 'setup'], 503);
            }
        } elseif ($configuredVariables !== count($config)) {
            throw new RuntimeException('Incomplete database environment.');
        }
        $hash = $config['enrollment_hash'];
        if (!is_string($hash) || !preg_match('/\A[0-9a-f]{64}\z/', $hash)) {
            throw new RuntimeException('Invalid enrollment hash.');
        }
        $database = new PDO($config['dsn'], $config['user'], $config['password'], [PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION]);
        $allowRelay = ($config['allow_picture_relay'] ?? false) === true;
        $allowDiagnostics = ($config['allow_diagnostics'] ?? false) === true;
        $allowH264Trial = ($config['allow_h264_trial'] ?? false) === true;
        $allowH264Https = ($config['allow_h264_https'] ?? false) === true;
        $isFastVideo = ($input['action'] ?? '') === 'relay'
            && ($input['lane'] ?? '') !== 'mouse'
            && in_array($input['phase'] ?? '', ['video_push', 'video_fetch'], true);
        if ($isFastVideo) {
            $previous = $database->query('SELECT payload FROM tarsnezet_signaling WHERE id = 1')->fetchColumn();
            $state = json_decode($previous, true, 32, JSON_THROW_ON_ERROR);
            try {
                $result = Signaling::handleVideoFast($database, $state, $input, time(), $allowRelay, $allowH264Https);
            } catch (PDOException $dbError) {
                if ($dbError->getCode() !== '42S02') {
                    throw $dbError;
                }
                $database->exec(
                    'CREATE TABLE IF NOT EXISTS tarsnezet_video_chunks (' .
                    'request_id VARCHAR(32) NOT NULL, ' .
                    'seq INT UNSIGNED NOT NULL, ' .
                    'frame MEDIUMTEXT NOT NULL, ' .
                    'key_start TINYINT(1) NOT NULL DEFAULT 0, ' .
                    'expires_at INT UNSIGNED NOT NULL, ' .
                    'PRIMARY KEY (request_id, seq), ' .
                    'INDEX idx_tarsnezet_video_expires (expires_at)' .
                    ') ENGINE=InnoDB DEFAULT CHARSET=utf8mb4'
                );
                $result = Signaling::handleVideoFast($database, $state, $input, time(), $allowRelay, $allowH264Https);
            }
        } else {
            $database->beginTransaction();
            try {
                $previous = $database->query('SELECT payload FROM tarsnezet_signaling WHERE id = 1 FOR UPDATE')->fetchColumn();
                $state = json_decode($previous, true, 32, JSON_THROW_ON_ERROR);
                $result = Signaling::handle($state, $input, $hash, time(), $allowRelay, $allowDiagnostics,
                    $allowH264Trial, $allowH264Https);
                $update = $database->prepare('UPDATE tarsnezet_signaling SET payload = ? WHERE id = 1');
                $update->execute([json_encode($state, JSON_THROW_ON_ERROR)]);
                $database->commit();
            } catch (Throwable $error) {
                $database->rollBack();
                throw $error;
            }
        }
    }
    reply($result);
} catch (Throwable) {
    reply(['ok' => false, 'error' => 'server'], 503);
}
