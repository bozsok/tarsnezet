<?php
declare(strict_types=1);

if (!defined('TARSNEZET_CONFIG_ACCESS')) {
    http_response_code(403);
    header('Content-Type: application/json; charset=utf-8');
    header('Cache-Control: no-store');
    echo '{"ok":false,"error":"private_config"}';
    exit;
}

return [
    'dsn' => 'mysql:host=localhost;dbname=tarsnezet;charset=utf8mb4',
    'user' => '',
    'password' => '',
    'enrollment_hash' => '',
    'allow_picture_relay' => false,
    'allow_diagnostics' => false,
    'allow_h264_trial' => false,
    'allow_h264_https' => false,
];
