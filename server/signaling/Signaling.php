<?php
declare(strict_types=1);

final class Signaling
{
    public static function handle(
        array &$state, array $input, string $enrollmentHash, int $now, bool $allowRelay = false,
        bool $allowDiagnostics = false, bool $allowH264 = false, bool $allowH264Https = false
    ): array
    {
        $state += ['devices' => [], 'codes' => [], 'requests' => []];
        $key = $input['key'] ?? null;
        if (!is_string($key) || !preg_match('/\A[0-9a-f]{64}\z/', $key)) {
            return self::error('identity');
        }
        $id = hash('sha256', $key);
        $operation = $input['action'] ?? '';
        $presence = $input['presence_session'] ?? null;
        if ($presence !== null && (!is_string($presence) || !preg_match('/\A[0-9a-f]{32}\z/', $presence))) {
            return self::error('presence');
        }
        if ($operation === 'register' && !isset($state['devices'][$id])) {
            $invite = $input['invite'] ?? null;
            if (!is_string($invite) || !hash_equals($enrollmentHash, hash('sha256', $invite))) {
                return self::error('invite');
            }
            if (count($state['devices']) >= 16) {
                return self::error('full');
            }
            $name = $input['name'] ?? null;
            if (!is_string($name) || trim($name) === '' || strlen($name) > 96 || preg_match('/[\x00-\x1f\x7f]/', $name)) {
                return self::error('name');
            }
            $state['devices'][$id] = ['name' => trim($name), 'peer' => null, 'attempts' => 0, 'retry_at' => 0];
        }
        if (!isset($state['devices'][$id])) {
            return self::error('identity');
        }

        $device = &$state['devices'][$id];
        if ($operation === 'register') {
            $device['presence_session'] = $presence;
            unset($device['departed'], $device['displays']);
        }
        if ($operation !== 'leave' && empty($device['departed']) &&
            ($presence === null || $presence === ($device['presence_session'] ?? null))) {
            $device['seen'] = $now;
        }
        foreach ($state['diagnostics'] ?? [] as $owner => $log) {
            if (!$allowDiagnostics || $log['until'] <= $now) {
                unset($state['diagnostics'][$owner]);
            }
        }
        foreach ($state['codes'] as $codeOwner => $entry) {
            if ($entry['until'] <= $now) {
                unset($state['codes'][$codeOwner]);
            }
        }
        foreach ($state['requests'] as $requestId => &$request) {
            if ($request['until'] <= $now && $request['status'] === 'pending') {
                $request['status'] = 'expired';
            }
            if (($request['media_until'] ?? 0) <= $now) {
                unset($request['offer'], $request['answer']);
            }
            if (isset($request['relay'])) {
                $relay = &$request['relay'];
                if (($relay['live']['until'] ?? 0) <= $now) {
                    unset($relay['live']);
                }
                foreach ($relay['video']['chunks'] ?? [] as $number => $chunk) {
                    if ($chunk['until'] <= $now) {
                        unset($relay['video']['chunks'][$number]);
                    }
                }
                if (($relay['frame_until'] ?? 0) <= $now) {
                    unset($relay['frame']);
                }
                if (!$allowRelay || $relay['viewer_until'] <= $now || $relay['host_until'] <= $now) {
                    unset($request['relay']);
                } elseif (isset($relay['video']) && !$allowH264Https) {
                    unset($request['relay']);
                }
                unset($relay);
            }
            if (!isset($request['relay']) && max($request['until'] + 120, $request['relay_stop_until'] ?? 0) <= $now) {
                unset($state['requests'][$requestId]);
            }
        }
        unset($request);

        switch ($operation) {
            case 'register':
            case 'poll':
                if (empty($device['departed']) && is_string($presence) && $presence === ($device['presence_session'] ?? null)) {
                    $displays = self::displaySummary($input['displays'] ?? null);
                    if ($displays !== null) {
                        $device['displays'] = $displays;
                    }
                    foreach ($state['requests'] as &$activeReq) {
                        if (isset($activeReq['relay'])) {
                            if ($activeReq['from'] === $id) {
                                $activeReq['relay']['viewer_until'] = $now + 30;
                                if (isset($activeReq['relay']['video'])) {
                                    $activeReq['relay']['video']['reader_seen'] = $now;
                                }
                            } elseif ($activeReq['to'] === $id) {
                                $activeReq['relay']['host_until'] = $now + 30;
                            }
                        }
                    }
                    unset($activeReq);
                }
                return self::snapshot($state, $id, $now, $allowH264, $allowRelay && $allowH264Https);
            case 'leave':
                if (!is_string($presence) || $presence !== ($device['presence_session'] ?? null)) {
                    return self::error('presence');
                }
                $device['departed'] = true;
                foreach ($state['requests'] as &$request) {
                    if (isset($request['relay']) && ($request['from'] === $id || $request['to'] === $id)) {
                        self::stopRelay($request, $id, $now, true);
                    }
                }
                unset($request);
                return ['ok' => true];
            case 'code':
                if (count(self::peerIds($device)) >= 16) {
                    return self::error('full');
                }
                do {
                    $code = sprintf('%06d', random_int(0, 999999));
                    $digest = hash_hmac('sha256', $code, $enrollmentHash);
                } while (in_array($digest, array_column($state['codes'], 'digest'), true));
                $state['codes'][$id] = ['digest' => $digest, 'until' => $now + 180];
                return ['ok' => true, 'code' => $code];
            case 'pair':
                if (count(self::peerIds($device)) >= 16) {
                    return self::error('full');
                }
                $code = $input['code'] ?? null;
                if (!is_string($code) || !preg_match('/\A[0-9]{6}\z/', $code)) {
                    return self::error('code');
                }
                if ($device['retry_at'] <= $now) {
                    $device['retry_at'] = $now + 60;
                    $device['attempts'] = 0;
                }
                if ($device['attempts'] >= 5) {
                    return self::error('retry');
                }
                ++$device['attempts'];
                $digest = hash_hmac('sha256', $code, $enrollmentHash);
                foreach ($state['codes'] as $target => $entry) {
                    if ($target !== $id && hash_equals($entry['digest'], $digest)) {
                        if (self::arePaired($state, $id, $target)) {
                            return self::error('paired');
                        }
                        if (count(self::peerIds($state['devices'][$target])) >= 16) {
                            return self::error('full');
                        }
                        $result = self::request($state, $id, $target, 'pair', $now);
                        if ($result['ok']) {
                            unset($state['codes'][$target]);
                        }
                        return $result;
                    }
                }
                return self::error('code');
            case 'view':
                $requestedPeer = is_string($input['peer'] ?? null) ? $input['peer'] : null;
                $peer = $requestedPeer ?? (self::peerIds($device)[0] ?? null);
                if ($peer === null || !self::arePaired($state, $id, $peer)) {
                    return self::error('unpaired');
                }
                if (!self::isOnline($state['devices'][$peer], $now)) {
                    return self::error('offline');
                }
                $result = self::request($state, $id, $peer, 'view', $now);
                if ($result['ok'] && $allowH264 && ($input['h264'] ?? false) === true) {
                    $state['requests'][$result['request']]['h264_offered'] = true;
                }
                if ($result['ok'] && $allowRelay && $allowH264Https && ($input['h264_https'] ?? false) === true) {
                    $state['requests'][$result['request']]['h264_https_offered'] = true;
                    $state['requests'][$result['request']]['h264_monitors_offered'] = ($input['h264_monitors'] ?? false) === true;
                }
                if ($result['ok'] && ($input['p2p'] ?? false) === true) {
                    $state['requests'][$result['request']]['p2p_offered'] = true;
                }
                if ($result['ok'] && $allowRelay && ($input['relay'] ?? false) === true) {
                    $state['requests'][$result['request']]['relay_offered'] = true;
                    $state['requests'][$result['request']]['sharp_offered'] = ($input['sharp'] ?? false) === true;
                    $state['requests'][$result['request']]['retry_offered'] = ($input['retry'] ?? false) === true;
                    $state['requests'][$result['request']]['mouse_offered'] = ($input['mouse'] ?? false) === true;
                    $state['requests'][$result['request']]['fast_mouse_offered'] = ($input['fast_mouse'] ?? false) === true;
                    $state['requests'][$result['request']]['live_offered'] = ($input['live_view'] ?? false) === true;
                }
                return $result;
            case 'decide':
                $requestId = $input['request'] ?? null;
                $allow = $input['allow'] ?? null;
                if (!is_string($requestId) || !is_bool($allow) || !isset($state['requests'][$requestId])) {
                    return self::error('request');
                }
                $request = &$state['requests'][$requestId];
                if ($request['to'] !== $id || $request['status'] !== 'pending') {
                    return self::error('request');
                }
                $sender = &$state['devices'][$request['from']];
                if ($allow && $request['kind'] === 'pair') {
                    if (self::arePaired($state, $id, $request['from'])) {
                        return self::error('paired');
                    }
                    if (count(self::peerIds($device)) >= 16 || count(self::peerIds($sender)) >= 16) {
                        return self::error('full');
                    }
                    self::addPeer($device, $request['from']);
                    self::addPeer($sender, $id);
                    unset($state['codes'][$id], $state['codes'][$request['from']]);
                } elseif ($request['kind'] === 'view' && !self::arePaired($state, $id, $request['from'])) {
                    return self::error('unpaired');
                }
                $request['status'] = $allow ? 'accepted' : 'denied';
                if ($allow && $request['kind'] === 'view' && ($input['media'] ?? false) === true) {
                    if ($allowRelay && $allowH264Https && !empty($request['h264_https_offered']) &&
                        ($input['h264_https'] ?? false) === true) {
                        $request['relay'] = [
                            'viewer_until' => $now + 30, 'host_until' => $now + 30, 'seq' => 0, 'retry' => true,
                            'mouse' => true, 'pointer' => ['seq' => 0], 'video' => ['chunks' => [], 'seq' => 0],
                        ];
                        $request['relay']['video']['monitors'] = !empty($request['h264_monitors_offered']) &&
                            ($input['h264_monitors'] ?? false) === true;
                        if (!empty($request['p2p_offered']) && ($input['p2p'] ?? false) === true) {
                            $request['p2p'] = true;
                            $request['media_until'] = $now + 30;
                        }
                    } elseif ($allowH264 && !empty($request['h264_offered']) && ($input['h264'] ?? false) === true) {
                        $request['h264'] = true;
                        $request['media_until'] = $now + 90;
                    } elseif ($allowRelay && !empty($request['relay_offered']) && ($input['relay'] ?? false) === true) {
                        $request['relay'] = ['viewer_until' => $now + 25, 'host_until' => $now + 25, 'seq' => 0];
                        $request['relay']['sharp'] = !empty($request['sharp_offered']) && ($input['sharp'] ?? false) === true;
                        $request['relay']['retry'] = !empty($request['retry_offered']) && ($input['retry'] ?? false) === true;
                        $request['relay']['mouse'] = !empty($request['mouse_offered']) && ($input['mouse'] ?? false) === true;
                        if ($request['relay']['mouse'] && !empty($request['fast_mouse_offered']) && ($input['fast_mouse'] ?? false) === true) {
                            $request['relay']['pointer'] = ['seq' => 0];
                            $request['relay']['live_view'] = !empty($request['live_offered']) && ($input['live_view'] ?? false) === true;
                        }
                    } else {
                        $request['media_until'] = $now + 90;
                    }
                }
                return [
                    'ok' => true, 'status' => $request['status'], 'relay' => isset($request['relay']),
                    'sharp' => $request['relay']['sharp'] ?? false,
                    'retry' => $request['relay']['retry'] ?? false,
                    'mouse' => $request['relay']['mouse'] ?? false,
                    'fast_mouse' => isset($request['relay']['pointer']),
                    'live_view' => $request['relay']['live_view'] ?? false,
                    'h264' => $request['h264'] ?? false,
                    'h264_https' => isset($request['relay']['video']),
                    'h264_monitors' => !empty($request['relay']['video']['monitors']),
                    'p2p' => !empty($request['p2p']),
                ];
            case 'relay':
                return self::relay($state, $input, $id, $now);
            case 'diagnostics_store':
            case 'diagnostics_read':
                return $allowDiagnostics ? self::diagnostics($state, $input, $id, $now) : self::error('diagnostics_disabled');
            case 'media_poll':
            case 'media_offer':
            case 'media_answer':
                $requestId = $input['request'] ?? null;
                if (!is_string($requestId) || !isset($state['requests'][$requestId])) {
                    return self::error('request');
                }
                $media = &$state['requests'][$requestId];
                if (($media['media_until'] ?? 0) <= $now || $media['status'] !== 'accepted' ||
                    ($media['to'] !== $id && $media['from'] !== $id) ||
                    !self::arePaired($state, $id, $media['to'] === $id ? $media['from'] : $media['to'])) {
                    return self::error('request');
                }
                if ($operation === 'media_poll') {
                    return ['ok' => true, 'offer' => $media['offer'] ?? null, 'answer' => $media['answer'] ?? null];
                }
                $offer = $operation === 'media_offer';
                $slot = $offer ? 'offer' : 'answer';
                $description = $input['sdp'] ?? null;
                if ($id !== ($offer ? $media['from'] : $media['to']) || (!$offer && empty($media['offer'])) ||
                    !is_string($description) || strlen($description) > 12000 || !str_starts_with($description, "v=0\r\n") ||
                    !str_contains($description, "\r\nm=application ") ||
                    (!empty($media['h264']) && !str_contains($description, "\r\nm=video ")) ||
                    (isset($media[$slot]) && $media[$slot] !== $description)) {
                    return self::error('media');
                }
                $media[$slot] = $description;
                return ['ok' => true];
            case 'forget':
                $requestedPeer = is_string($input['peer'] ?? null) ? $input['peer'] : null;
                $peer = $requestedPeer ?? (self::peerIds($device)[0] ?? null);
                if ($peer !== null && isset($state['devices'][$peer])) {
                    self::removePeer($device, $peer);
                    self::removePeer($state['devices'][$peer], $id);
                    if (($state['diagnostics'][$id]['peer'] ?? null) === $peer) {
                        unset($state['diagnostics'][$id]['peer']);
                    }
                    if (($state['diagnostics'][$peer]['peer'] ?? null) === $id) {
                        unset($state['diagnostics'][$peer]['peer']);
                    }
                    foreach ($state['requests'] as &$request) {
                        if ($request['kind'] === 'view' &&
                            (($request['from'] === $id && $request['to'] === $peer) ||
                             ($request['from'] === $peer && $request['to'] === $id))) {
                            $request['status'] = 'expired';
                            unset($request['relay'], $request['media_until'], $request['offer'], $request['answer']);
                        }
                    }
                }
                return ['ok' => true];
            default:
                return self::error('action');
        }
    }

    private static function diagnostics(array &$state, array $input, string $id, int $now): array
    {
        $requestedPeer = is_string($input['peer'] ?? null) ? $input['peer'] : null;
        $peer = $requestedPeer ?? (self::peerIds($state['devices'][$id])[0] ?? null);
        if ($peer !== null && !self::arePaired($state, $id, $peer)) {
            $peer = null;
        }
        $ownLog = $state['diagnostics'][$id] ?? [];
        if ($input['action'] === 'diagnostics_read') {
            $peerLog = $peer === null ? [] : ($state['diagnostics'][$peer] ?? []);
            return [
                'ok' => true,
                'diagnostic_log' => $ownLog['lines'] ?? [],
                'peer_diagnostic_log' => $peer !== null && self::arePaired($state, $id, $peer) ? ($peerLog['lines'] ?? []) : [],
            ];
        }
        $lines = $input['lines'] ?? null;
        if (!is_array($lines) || !array_is_list($lines) || count($lines) < 1 || count($lines) > 40) {
            return self::error('diagnostics');
        }
        $events = 'LoggingStarted|LoggingStopped|Connected|SignalingError|SignalingRecovered|SessionStarted|SessionReady|'
            . 'SessionError|SessionEnded|AppClosed|MonitorSelected|SourceUnavailable|FrameStats|FrameError|FrameEnded|LocalStop|WindowsLocked|'
            . 'P2pConnected|P2pFallback';
        $format = '/\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}Z '
            . '(?:none|(?:viewer|host)_(?:https|direct)) (?:' . $events . ')(?: [0-9]{1,8}){3}\z/';
        foreach ($lines as $line) {
            if (!is_string($line) || strlen($line) > 110 || !preg_match($format, $line)) {
                return self::error('diagnostics');
            }
        }
        $previous = ($ownLog['peer'] ?? null) === $peer ? ($ownLog['lines'] ?? []) : [];
        $state['diagnostics'][$id] = [
            'peer' => $peer,
            'lines' => array_values(array_slice(array_unique(array_merge($previous, $lines)), -200)),
            'until' => $now + 2 * 86400,
        ];
        return ['ok' => true];
    }

    private static function relay(array &$state, array $input, string $id, int $now): array
    {
        $requestId = $input['request'] ?? null;
        if (!is_string($requestId) || !isset($state['requests'][$requestId])) {
            return self::error('request');
        }
        $request = &$state['requests'][$requestId];
        $viewer = $request['from'] === $id;
        $peer = $viewer ? $request['to'] : $request['from'];
        if ((!$viewer && $request['to'] !== $id) || !self::arePaired($state, $id, $peer)) {
            return self::error('request');
        }
        $phase = $input['phase'] ?? '';
        if (!isset($request['relay'])) {
            if (($request['relay_stop_until'] ?? 0) > $now) {
                if ($phase === 'end') {
                    return ['ok' => true];
                }
                if (($request['relay_stopped_by'] ?? null) === $peer) {
                    return self::error('peer_stopped');
                }
            }
            return self::error('request');
        }
        $session = &$request['relay'];
        $isPointerLane = ($input['lane'] ?? '') === 'mouse';
        if ($isPointerLane && (!isset($session['pointer']) || !in_array($phase, ['command', 'next', 'frame', 'fetch', 'event'], true))) {
            return self::error('request');
        }
        if ($isPointerLane) {
            $relay = &$session['pointer'];
            if (($relay['frame_until'] ?? 0) <= $now) {
                unset($relay['frame']);
            }
        } else {
            $relay = &$session;
        }
        $role = $viewer ? 'viewer' : 'host';
        $other = $viewer ? 'host' : 'viewer';
        $seq = $input['seq'] ?? null;
        $retry = !empty($session['retry']);

        if (!$isPointerLane && is_string($phase) && str_starts_with($phase, 'live_')) {
            return self::live($session, $input, $viewer, $now);
        }
        if (!$isPointerLane && is_string($phase) && str_starts_with($phase, 'video_')) {
            return self::video($session, $input, $viewer, $now);
        }

        switch ($phase) {
            case 'end':
                self::stopRelay($request, $id, $now, ($input['user_stopped'] ?? false) === true);
                return ['ok' => true];
            case 'hello':
                $public = $input['public_key'] ?? '';
                $decoded = self::decodeRelay($public, 96);
                if ($decoded === false || strlen($decoded) !== 72 || (isset($relay[$role]) && $relay[$role] !== $public)) {
                    return self::error('media');
                }
                $relay[$role] = $public;
                $relay[$role . '_until'] = $now + 25;
                if (($input['pointer_events'] ?? false) === true) {
                    $relay[$role . '_pointer_events'] = true;
                }
                return ['ok' => true, 'public_key' => $relay[$other] ?? null, 'pointer_events' =>
                    isset($session['video'], $relay[$role . '_pointer_events'], $relay[$other . '_pointer_events'])];
            case 'event':
                $command = $input['command'] ?? null;
                if (!$isPointerLane || !$viewer || !isset($session['video'], $session['viewer'], $session['host']) ||
                    !is_int($seq) || !is_string($command) ||
                    !preg_match('/\AMOUSE [0-9a-f]{32} [0-9a-f]{32} (?:RELEASE|[0-9]{1,8} [0-9]{1,5} [0-9]{1,5} (?:MOVE|LEFT|RIGHT|UP|DOWN|LDOWN|LUP|HOLD))\z/', $command)) {
                    return self::error('media');
                }
                $last = $relay['event_seq'] ?? 0;
                if ($seq === $last && $command === ($relay['event_command'] ?? null)) {
                    return ['ok' => true];
                }
                if ($seq !== $last + 1) {
                    return self::error('media');
                }
                $relay['event_seq'] = $seq;
                $relay['event_command'] = $command;
                $relay['events'][$seq] = ['seq' => $seq, 'command' => $command, 'until' => $now + 2];
                while (count($relay['events']) > 16) {
                    unset($relay['events'][array_key_first($relay['events'])]);
                }
                return ['ok' => true];
            case 'command':
                $command = $input['command'] ?? null;
                $mouse = is_string($command) && !empty($session['mouse']) &&
                    preg_match('/\AMOUSE [0-9a-f]{32} (?:ASK|STATUS|STOP|[0-9a-f]{32} (?:RELEASE|[0-9]{1,8} [0-9]{1,5} [0-9]{1,5} (?:MOVE|LEFT|RIGHT|UP|DOWN|LDOWN|LUP|HOLD)))\z/', $command);
                $videoCommand = is_string($command) && isset($session['video']) &&
                    preg_match(!empty($session['video']['monitors'])
                        ? '/\AVIDEO [0-9a-f]{32} [0-9]{1,8}\z/' : '/\AVIDEO [0-9a-f]{32}\z/', $command);
                if (!$viewer || !isset($session['viewer'], $session['host']) || !is_int($seq) ||
                    !is_string($command) || ($isPointerLane && !$mouse) ||
                    ($mouse && !$isPointerLane && preg_match('/ (?:LDOWN|LUP|HOLD|RELEASE)\z/', $command)) ||
                    (!$mouse && !$videoCommand && !preg_match('/\A(?:OPEN|FRAME [0-9a-f]{32} [0-9]{1,8} [01](?: SHARP)?)\z/', $command)) ||
                    (str_ends_with($command, ' SHARP') && empty($session['sharp']))) {
                    return self::error('media');
                }
                if ($retry && $seq === $relay['seq'] && $command === ($relay['last_command'] ?? null)) {
                    if (!$isPointerLane) {
                        $session['viewer_until'] = $now + 25;
                    }
                    return ['ok' => true];
                }
                if ($seq !== $relay['seq'] + 1) {
                    return self::error('media');
                }
                $relay['seq'] = $seq;
                $relay['command'] = $command;
                if ($isPointerLane && str_ends_with($command, ' STOP')) {
                    unset($relay['events']);
                }
                $pointer = $mouse && !preg_match('/ (?:ASK|STATUS|STOP|RELEASE)\z/', $command);
                $relay['mouse_until'] = $pointer ? $now + 3 : 0;
                if ($retry) {
                    $relay['last_command'] = $command;
                }
                if (!$isPointerLane) {
                    $session['viewer_until'] = $now + 25;
                    if ($videoCommand) {
                        $session['video']['reader_seen'] = $now;
                    }
                    unset($session['live']);
                }
                unset($relay['frame']);
                return ['ok' => true];
            case 'next':
                if ($viewer) {
                    return self::error('media');
                }
                if (!$isPointerLane) {
                    $session['host_until'] = $now + 25;
                }
                $events = [];
                if ($isPointerLane && isset($session['video']) && is_int($input['event_after'] ?? null)) {
                    foreach ($relay['events'] ?? [] as $number => $event) {
                        if ($number <= $input['event_after'] || $event['until'] <= $now) {
                            unset($relay['events'][$number]);
                        } else {
                            $events[] = ['seq' => $number, 'command' => $event['command']];
                        }
                    }
                }
                return [
                    'ok' => true, 'seq' => $relay['seq'], 'command' => $relay['command'] ?? null,
                    'events' => $events,
                    'mouse_expired' => ($relay['mouse_until'] ?? 0) > 0 && $relay['mouse_until'] <= $now,
                    'live_command' => $isPointerLane ? null : ($session['live']['command'] ?? null),
                    'generation' => $isPointerLane ? 0 : ($session['live']['generation'] ?? 0),
                ];
            case 'frame':
                $frame = $input['frame'] ?? null;
                if ($viewer || !is_int($seq)) {
                    return self::error('media');
                }
                if ($retry && ($relay['last_frame_seq'] ?? null) === $seq) {
                    if (!is_string($frame) || strlen($frame) > ($isPointerLane ? 512 : 525000) ||
                        !hash_equals($relay['last_frame_hash'], hash('sha256', $frame))) {
                        return self::error('media');
                    }
                    if (!$isPointerLane) {
                        $session['host_until'] = $now + 25;
                    }
                    return ['ok' => true];
                }
                $sharper = !empty($relay['sharp']) && str_ends_with($relay['command'] ?? '', ' SHARP');
                if ($seq !== $relay['seq'] || empty($relay['command']) ||
                    self::decodeRelay($frame, $isPointerLane ? 512 : ($sharper ? 525000 : 164000)) === false) {
                    return self::error('media');
                }
                $relay['frame'] = $frame;
                $relay['frame_until'] = $now + ($retry ? 25 : 8);
                if (!$isPointerLane) {
                    $session['host_until'] = $now + 25;
                }
                if ($retry) {
                    $relay['last_frame_seq'] = $seq;
                    $relay['last_frame_hash'] = hash('sha256', $frame);
                }
                unset($relay['command']);
                return ['ok' => true];
            case 'fetch':
                if (!$viewer || !is_int($seq) || $seq !== $relay['seq']) {
                    return self::error('media');
                }
                $frame = $relay['frame'] ?? null;
                if ($retry) {
                    if (!$isPointerLane) {
                        $session['viewer_until'] = $now + 25;
                    }
                } else {
                    unset($relay['frame']);
                }
                return ['ok' => true, 'frame' => $frame];
            default:
                return self::error('action');
        }
    }

    private static function stopRelay(array &$request, string $id, int $now, bool $orderly): void
    {
        if ($orderly) {
            $request['relay_stopped_by'] = $id;
            $request['relay_stop_until'] = $now + 30;
        }
        unset($request['relay'], $request['media_until']);
    }

    public static function handleVideoFast(
        PDO $database, array $state, array $input, int $now, bool $allowRelay, bool $allowH264Https
    ): array
    {
        if (!$allowRelay || !$allowH264Https) {
            return self::error('request');
        }
        $key = $input['key'] ?? null;
        if (!is_string($key) || !preg_match('/\A[0-9a-f]{64}\z/', $key)) {
            return self::error('identity');
        }
        $id = hash('sha256', $key);
        $requestId = $input['request'] ?? null;
        if (!is_string($requestId) || !isset($state['devices'][$id], $state['requests'][$requestId])) {
            return self::error('request');
        }
        $request = $state['requests'][$requestId];
        $viewer = $request['from'] === $id;
        $peer = $viewer ? $request['to'] : $request['from'];
        if ((!$viewer && $request['to'] !== $id) || !self::arePaired($state, $id, $peer)) {
            return self::error('request');
        }
        if (!isset($request['relay'])) {
            if (($request['relay_stop_until'] ?? 0) > $now && ($request['relay_stopped_by'] ?? null) === $peer) {
                return self::error('peer_stopped');
            }
            return self::error('request');
        }
        $session = $request['relay'];
        if (($session['viewer_until'] ?? 0) <= $now || ($session['host_until'] ?? 0) <= $now ||
            !isset($session['video']['reader_seen'], $session['viewer'], $session['host'])) {
            return self::error('request');
        }
        $seq = $input['seq'] ?? null;
        if (!is_int($seq) || $seq < 0 || $seq > 2147483647) {
            return self::error('media');
        }
        $phase = $input['phase'] ?? '';
        if ($phase === 'video_push' && !$viewer) {
            if ($seq < 1) {
                return self::error('media');
            }
            $frame = $input['frame'] ?? null;
            if (!is_string($frame) || strlen($frame) > 525000 || self::decodeRelay($frame, 525000) === false) {
                return self::error('media');
            }
            $insert = $database->prepare(
                'INSERT INTO tarsnezet_video_chunks (request_id, seq, frame, key_start, expires_at) ' .
                'VALUES (?, ?, ?, ?, ?) ' .
                'ON DUPLICATE KEY UPDATE frame = VALUES(frame), key_start = VALUES(key_start), expires_at = VALUES(expires_at)'
            );
            $insert->execute([$requestId, $seq, $frame, ($input['key_start'] ?? false) === true ? 1 : 0, $now + 8]);
            $cleanup = $database->prepare(
                'DELETE FROM tarsnezet_video_chunks WHERE (request_id = ? AND seq <= ?) OR expires_at <= ?'
            );
            $cleanup->execute([$requestId, max(0, $seq - 12), $now]);
            return ['ok' => true];
        }
        if ($phase === 'video_fetch' && $viewer) {
            $query = $database->prepare(
                'SELECT seq, frame, key_start FROM tarsnezet_video_chunks ' .
                'WHERE request_id = ? AND seq > ? AND expires_at > ? ORDER BY seq ASC LIMIT 12'
            );
            $query->execute([$requestId, $seq, $now]);
            $rows = $query->fetchAll(PDO::FETCH_ASSOC);
            $multiple = ($input['batch'] ?? false) === true;
            if ($multiple && count($rows) >= 4) {
                $latestKeyIndex = null;
                foreach ($rows as $idx => $row) {
                    if (!empty($row['key_start'])) {
                        $latestKeyIndex = $idx;
                    }
                }
                if ($latestKeyIndex !== null && $latestKeyIndex > 0) {
                    $rows = array_slice($rows, $latestKeyIndex);
                }
            }
            $frames = [];
            $bytes = 0;
            foreach ($rows as $row) {
                $number = (int)$row['seq'];
                $chunkFrame = (string)$row['frame'];
                if (!$multiple) {
                    return ['ok' => true, 'seq' => $number, 'frame' => $chunkFrame];
                }
                $length = strlen($chunkFrame);
                if (count($frames) >= 4 || $bytes + $length > 525000) {
                    break;
                }
                $frames[] = ['seq' => $number, 'frame' => $chunkFrame];
                $bytes += $length;
            }
            return ['ok' => true, 'video_frames' => $frames];
        }
        return self::error('media');
    }

    private static function video(array &$session, array $input, bool $viewer, int $now): array
    {
        if (!isset($session['video']['reader_seen'], $session['viewer'], $session['host'])) {
            return self::error('request');
        }
        $seq = $input['seq'] ?? null;
        if (!is_int($seq) || $seq < 0 || $seq > 2147483647) {
            return self::error('media');
        }
        $video = &$session['video'];
        if ($input['phase'] === 'video_push' && !$viewer) {
            if ($video['reader_seen'] <= $now - 20) {
                return self::error('request');
            }
            $frame = $input['frame'] ?? null;
            if (!is_string($frame) || strlen($frame) > 525000) {
                return self::error('media');
            }
            $digest = hash('sha256', $frame);
            if ($seq === $video['seq'] && hash_equals($video['last_hash'] ?? '', $digest)) {
                return ['ok' => true];
            }
            if ($seq !== $video['seq'] + 1 || self::decodeRelay($frame, 525000) === false) {
                return self::error('media');
            }
            $video['seq'] = $seq;
            $video['last_hash'] = $digest;
            $video['chunks'][$seq] = ['frame' => $frame, 'until' => $now + 6,
                'key_start' => ($input['key_start'] ?? false) === true];
            while (count($video['chunks']) > 8) {
                unset($video['chunks'][array_key_first($video['chunks'])]);
            }
            $session['host_until'] = $now + 30;
            return ['ok' => true];
        }
        if ($input['phase'] === 'video_fetch' && $viewer && $seq <= $video['seq']) {
            $video['reader_seen'] = $now;
            $session['viewer_until'] = $now + 30;
            $multiple = ($input['batch'] ?? false) === true;
            if ($multiple && $video['seq'] - $seq >= 4) {
                foreach ($video['chunks'] as $number => $chunk) {
                    if ($number > $seq && !empty($chunk['key_start'])) {
                        $seq = $number - 1;
                    }
                }
            }
            $frames = [];
            $bytes = 0;
            foreach ($video['chunks'] as $number => $chunk) {
                if ($number > $seq) {
                    if (!$multiple) {
                        return ['ok' => true, 'seq' => $number, 'frame' => $chunk['frame']];
                    }
                    $length = strlen($chunk['frame']);
                    if (count($frames) >= 4 || $bytes + $length > 525000) {
                        break;
                    }
                    $frames[] = ['seq' => $number, 'frame' => $chunk['frame']];
                    $bytes += $length;
                } else {
                    unset($video['chunks'][$number]);
                }
            }
            return ['ok' => true, 'video_frames' => $frames];
        }
        return self::error('media');
    }

    private static function live(array &$session, array $input, bool $viewer, int $now): array
    {
        $generation = $input['generation'] ?? null;
        if (empty($session['live_view']) || !isset($session['viewer'], $session['host']) ||
            !is_int($generation) || $generation < 1 || $generation > 2147483647) {
            return self::error('media');
        }
        $phase = $input['phase'];
        if ($phase === 'live_select' && $viewer) {
            $command = $input['command'] ?? null;
            if (!is_string($command) || !preg_match('/\AFRAME [0-9a-f]{32} [0-9]{1,8} [01]\z/', $command)) {
                return self::error('media');
            }
            $latest = $session['live_generation'] ?? 0;
            if ($generation < $latest || ($generation === $latest && $command !== ($session['live']['command'] ?? null))) {
                return self::error('media');
            }
            if ($generation > $latest) {
                $session['live_generation'] = $generation;
                $session['live'] = ['generation' => $generation, 'command' => $command, 'seq' => 0];
                unset($session['frame']);
            }
            $session['live']['until'] = $now + 5;
            $session['viewer_until'] = $now + 25;
            return ['ok' => true];
        }

        $seq = $input['seq'] ?? null;
        if (!is_int($seq) || $seq < 0 || $seq > 2147483647) {
            return self::error('media');
        }
        if ($phase === 'live_publish' && !$viewer) {
            if (($session['live']['generation'] ?? null) !== $generation || $seq <= $session['live']['seq']) {
                return ['ok' => true];
            }
            $frame = $input['frame'] ?? null;
            if (self::decodeRelay($frame, 44500) === false) {
                return self::error('media');
            }
            $session['live']['seq'] = $seq;
            $session['live']['frame'] = $frame;
            $session['host_until'] = $now + 25;
            return ['ok' => true];
        }
        if ($phase === 'live_fetch' && $viewer) {
            if (($session['live']['generation'] ?? null) !== $generation) {
                return ['ok' => true, 'generation' => 0];
            }
            $session['live']['until'] = $now + 5;
            $session['viewer_until'] = $now + 25;
            $current = $session['live']['seq'];
            return [
                'ok' => true, 'generation' => $generation, 'seq' => $current,
                'frame' => $current > $seq ? ($session['live']['frame'] ?? null) : null,
            ];
        }
        return self::error('media');
    }

    private static function decodeRelay($value, int $limit): string|false
    {
        if (!is_string($value) || $value === '' || strlen($value) > $limit ||
            !preg_match('/\A[A-Za-z0-9+\/=]+\z/', $value)) {
            return false;
        }
        return base64_decode($value, true);
    }

    private static function request(array &$state, string $from, string $to, string $kind, int $now): array
    {
        foreach ($state['requests'] as $request) {
            $endpoints = [$request['from'], $request['to']];
            if (($request['status'] === 'pending' && in_array($to, $endpoints, true)) ||
                (isset($request['relay']) && (in_array($to, $endpoints, true) || in_array($from, $endpoints, true)))) {
                return self::error('busy');
            }
        }
        if (count($state['requests']) >= 128) {
            return self::error('busy');
        }
        $id = bin2hex(random_bytes(16));
        $state['requests'][$id] = [
            'from' => $from, 'to' => $to, 'kind' => $kind, 'status' => 'pending', 'until' => $now + 45,
        ];
        return ['ok' => true, 'request' => $id];
    }

    private static function snapshot(array $state, string $id, int $now, bool $allowH264, bool $allowH264Https): array
    {
        $peersList = [];
        foreach (self::peerIds($state['devices'][$id]) as $pid) {
            if (!self::arePaired($state, $id, $pid)) {
                continue;
            }
            $p = $state['devices'][$pid];
            $pOnline = self::isOnline($p, $now);
            $peersList[] = [
                'id' => $pid,
                'name' => $p['name'],
                'online' => $pOnline,
                'displays' => $pOnline ? ($p['displays'] ?? []) : [],
            ];
        }
        $primary = $peersList[0] ?? null;
        $requests = [];
        foreach ($state['requests'] as $requestId => $request) {
            if ($request['from'] !== $id && $request['to'] !== $id) {
                continue;
            }
            $incoming = $request['to'] === $id;
            $other = $incoming ? $request['from'] : $request['to'];
            $requests[] = [
                'id' => $requestId, 'kind' => $request['kind'], 'status' => $request['status'],
                'incoming' => $incoming, 'name' => $state['devices'][$other]['name'],
                'peer_id' => $other,
                'media' => ($request['media_until'] ?? 0) > $now,
                'relay' => isset($request['relay']),
                'relay_viewer_ready' => isset($request['relay']['viewer']),
                'sharp' => $request['relay']['sharp'] ?? false,
                'retry' => $request['relay']['retry'] ?? false,
                'mouse' => $request['relay']['mouse'] ?? false,
                'fast_mouse' => isset($request['relay']['pointer']),
                'live_view' => $request['relay']['live_view'] ?? false,
                'h264' => $request['h264'] ?? false,
                'h264_offered' => $incoming && $allowH264 && !empty($request['h264_offered']),
                'h264_https' => isset($request['relay']['video']),
                'h264_https_offered' => $incoming && $allowH264Https && !empty($request['h264_https_offered']),
                'h264_monitors' => !empty($request['relay']['video']['monitors']),
                'h264_monitors_offered' => $incoming && $allowH264Https && !empty($request['h264_monitors_offered']),
                'p2p' => !empty($request['p2p']),
                'p2p_offered' => $incoming && !empty($request['p2p_offered']),
            ];
        }
        return [
            'ok' => true,
            'peer' => $primary['name'] ?? null,
            'peer_id' => $primary['id'] ?? null,
            'online' => $primary['online'] ?? false,
            'peer_displays' => $primary['displays'] ?? [],
            'peers' => $peersList,
            'requests' => $requests,
        ];
    }

    private static function peerIds(array $device): array
    {
        $peers = is_array($device['peers'] ?? null) ? $device['peers'] : [];
        if (($device['peer'] ?? null) !== null && !in_array($device['peer'], $peers, true)) {
            array_unshift($peers, $device['peer']);
        }
        return array_values(array_unique(array_filter($peers, 'is_string')));
    }

    private static function arePaired(array $state, string $a, string $b): bool
    {
        return isset($state['devices'][$a], $state['devices'][$b])
            && in_array($b, self::peerIds($state['devices'][$a]), true)
            && in_array($a, self::peerIds($state['devices'][$b]), true);
    }

    private static function addPeer(array &$device, string $peerId): void
    {
        $peers = self::peerIds($device);
        if (!in_array($peerId, $peers, true)) {
            $peers[] = $peerId;
        }
        $device['peers'] = $peers;
        if (($device['peer'] ?? null) === null) {
            $device['peer'] = $peerId;
        }
    }

    private static function removePeer(array &$device, string $peerId): void
    {
        $peers = array_values(array_filter(self::peerIds($device), static fn(string $p): bool => $p !== $peerId));
        $device['peers'] = $peers;
        $device['peer'] = $peers[0] ?? null;
    }

    private static function displaySummary(mixed $input): ?array
    {
        if (!is_array($input) || !array_is_list($input) || count($input) > 16) {
            return null;
        }
        $result = [];
        foreach ($input as $display) {
            if (!is_array($display) || !is_int($display['number'] ?? null) ||
                $display['number'] < 1 || $display['number'] > 999 || isset($result[$display['number']]) ||
                !is_int($display['width'] ?? null) || !is_int($display['height'] ?? null) ||
                $display['width'] < 1 || $display['width'] > 32768 || $display['height'] < 1 || $display['height'] > 32768 ||
                !is_bool($display['primary'] ?? null)) {
                return null;
            }
            $result[$display['number']] = [
                'number' => $display['number'], 'width' => $display['width'],
                'height' => $display['height'], 'primary' => $display['primary'],
            ];
        }
        ksort($result, SORT_NUMERIC);
        return array_values($result);
    }

    private static function isOnline(array $device, int $now): bool
    {
        return empty($device['departed']) && $device['seen'] > $now - 20;
    }

    private static function error(string $reason): array
    {
        return ['ok' => false, 'error' => $reason];
    }
}
