import 'package:flutter/material.dart';
import '../services/brand.dart';
import '../services/api_service.dart';
import '../services/tls_pin.dart';

const _ink = Color(0xFF181C20);

/// Lets the user keep several server addresses (office Wi-Fi, Tailscale, ...),
/// test each one, and choose which one the app uses.
Future<void> showServerSettings(BuildContext context) {
  return showModalBottomSheet<void>(
    context: context,
    isScrollControlled: true,
    showDragHandle: true,
    builder: (_) => const _ServerSettingsSheet(),
  );
}

class _ServerSettingsSheet extends StatefulWidget {
  const _ServerSettingsSheet();
  @override
  State<_ServerSettingsSheet> createState() => _ServerSettingsSheetState();
}

class _ServerSettingsSheetState extends State<_ServerSettingsSheet> {
  late List<SavedServer> _servers;
  late String _active;
  final Map<String, ConnectionTestResult?> _results = {};
  final Set<String> _testing = {};

  final _name = TextEditingController();
  final _url = TextEditingController();
  ConnectionTestResult? _newResult;
  bool _testingNew = false;

  @override
  void initState() {
    super.initState();
    _servers = ApiService.savedServers;
    _active = ApiService.baseUrl;
    if (!_servers.any((s) => s.url == _active)) {
      _servers = [SavedServer('Main server', _active), ..._servers];
    }
    // every saved server is checked as soon as the menu opens, so it is clear which ones work
    WidgetsBinding.instance.addPostFrameCallback((_) => _testAll());
  }

  /// Checks every saved server at the same time. No questions are asked here: a server whose fingerprint
  /// was never checked shows "Needs your OK", and its own Test button asks.
  Future<void> _testAll() async {
    final servers = List<SavedServer>.of(_servers);
    setState(() => _testing.addAll(servers.map((s) => s.url)));
    await Future.wait(servers.map((s) async {
      final result = await ApiService.testConnection(s.url);
      if (!mounted) return;
      setState(() {
        _testing.remove(s.url);
        _results[s.url] = result;
      });
    }));
  }

  @override
  void dispose() {
    _name.dispose();
    _url.dispose();
    super.dispose();
  }

  /// Tests [url]. The first time, the server's certificate fingerprint is shown to compare with the
  /// one Setup printed on the PC; on Trust it is saved and the test runs again.
  Future<ConnectionTestResult> _testWithTrust(String url) async {
    final result = await ApiService.testConnection(url);
    final fp = result.fingerprint;
    if (fp == null || !mounted) return result;

    final trust = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Trust this server?'),
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const Text('Check that this matches the fingerprint shown on the PC:'),
            const SizedBox(height: 12),
            SelectableText(
              groupFingerprint(fp),
              style: const TextStyle(fontFamily: 'monospace', fontWeight: FontWeight.w600),
            ),
            const SizedBox(height: 12),
            const Text('If it is different, press Cancel and ask the owner.'),
          ],
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Trust')),
        ],
      ),
    );
    if (trust != true) {
      return const ConnectionTestResult(false, 'Not trusted. The phone will not use this server.');
    }
    await ApiService.trustServer(url, fp);
    return ApiService.testConnection(url);
  }

  Future<void> _test(SavedServer s) async {
    setState(() => _testing.add(s.url));
    final result = await _testWithTrust(s.url);
    if (!mounted) return;
    setState(() {
      _testing.remove(s.url);
      _results[s.url] = result;
    });
  }

  Future<void> _use(SavedServer s) async {
    await ApiService.setBaseUrl(s.url);
    await ApiService.saveServers(_servers);
    if (!mounted) return;
    setState(() => _active = s.url);
  }

  Future<void> _delete(SavedServer s) async {
    if (_servers.length <= 1 || s.url == _active) return;
    setState(() => _servers.removeWhere((x) => x.url == s.url));
    await ApiService.saveServers(_servers);
  }

  Future<void> _testNew() async {
    setState(() {
      _testingNew = true;
      _newResult = null;
    });
    final result = await _testWithTrust(_url.text);
    if (!mounted) return;
    setState(() {
      _testingNew = false;
      _newResult = result;
    });
  }

  Future<void> _addNew({required bool useNow}) async {
    final url = ApiService.normalizeUrl(_url.text);
    final name = _name.text.trim().isEmpty ? url : _name.text.trim();

    if (url.isEmpty || Uri.tryParse(url)?.host.isEmpty != false) {
      setState(() => _newResult = ConnectionTestResult(false, 'Enter a valid address.'));
      return;
    }
    if (_servers.any((s) => s.url == url)) {
      setState(() => _newResult = ConnectionTestResult(false, 'This address is already saved.'));
      return;
    }

    final server = SavedServer(name, url);
    setState(() {
      _servers.add(server);
      _name.clear();
      _url.clear();
      _newResult = null;
    });
    await ApiService.saveServers(_servers);
    if (useNow) await _use(server);
  }

  @override
  Widget build(BuildContext context) {
    final anyTesting = _testing.isNotEmpty;
    return SafeArea(
      child: SingleChildScrollView(
        padding: EdgeInsets.fromLTRB(20, 0, 20, 20 + MediaQuery.of(context).viewInsets.bottom),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Row(children: [
              Container(
                width: 40,
                height: 40,
                decoration: BoxDecoration(color: _maroonTint, borderRadius: BorderRadius.circular(Brand.rControl)),
                child: const Icon(Icons.dns_outlined, color: _maroon, size: 22),
              ),
              const SizedBox(width: 12),
              const Expanded(
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text('Server connection', style: TextStyle(fontSize: 19, fontWeight: FontWeight.w800, color: _ink)),
                  SizedBox(height: 2),
                  Text('Which system this app talks to',
                      style: TextStyle(color: _muted, fontSize: 12.5)),
                ]),
              ),
            ]),
            const SizedBox(height: 10),
            const Text(
              'Use the local address when you are on the shop Wi-Fi, and the Tailscale address when you are somewhere else.',
              style: TextStyle(color: _muted, fontSize: 12),
            ),
            const SizedBox(height: 18),

            // ---- saved servers
            Row(children: [
              Text('SAVED SERVERS (${_servers.length})',
                  style: const TextStyle(fontSize: 11.5, letterSpacing: 1.1, fontWeight: FontWeight.w800, color: _muted)),
              const Spacer(),
              TextButton.icon(
                onPressed: anyTesting ? null : _testAll,
                style: TextButton.styleFrom(foregroundColor: _maroon, visualDensity: VisualDensity.compact),
                icon: const Icon(Icons.refresh_rounded, size: 18),
                label: const Text('Test all', style: TextStyle(fontWeight: FontWeight.w700)),
              ),
            ]),
            const SizedBox(height: 6),
            ..._servers.map(_serverCard),

            // ---- add a server
            const SizedBox(height: 10),
            Container(
              padding: const EdgeInsets.fromLTRB(14, 14, 14, 14),
              decoration: BoxDecoration(
                color: Colors.white,
                borderRadius: BorderRadius.circular(Brand.rCard),
                border: Border.all(color: const Color(0xFFE6DADA)),
              ),
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                const Row(children: [
                  Icon(Icons.add_circle_outline, color: _maroon, size: 20),
                  SizedBox(width: 8),
                  Text('Add a server', style: TextStyle(fontWeight: FontWeight.w800, color: _ink, fontSize: 15)),
                ]),
                const SizedBox(height: 12),
                TextField(
                  controller: _name,
                  maxLength: 40,
                  decoration: const InputDecoration(
                    labelText: 'Name (e.g. Tailscale)',
                    prefixIcon: Icon(Icons.label_outline),
                    counterText: '',
                  ),
                ),
                const SizedBox(height: 10),
                TextField(
                  controller: _url,
                  keyboardType: TextInputType.url,
                  onChanged: (_) => setState(() => _newResult = null),
                  decoration: const InputDecoration(
                    labelText: 'Address (e.g. 100.64.1.2 or 192.168.1.2:5159)',
                    prefixIcon: Icon(Icons.link),
                  ),
                ),
                if (_newResult != null) ...[
                  const SizedBox(height: 10),
                  _resultLine(_newResult!),
                ],
                const SizedBox(height: 12),
                Row(children: [
                  Expanded(
                    child: OutlinedButton.icon(
                      onPressed: _testingNew ? null : _testNew,
                      icon: _testingNew ? const _Spinner() : const Icon(Icons.wifi_tethering, size: 18),
                      label: const Text('Test'),
                    ),
                  ),
                  const SizedBox(width: 10),
                  Expanded(
                    child: FilledButton.icon(
                      onPressed: () => _addNew(useNow: true),
                      icon: const Icon(Icons.check, size: 18),
                      label: const Text('Save & use'),
                    ),
                  ),
                ]),
              ]),
            ),
          ],
        ),
      ),
    );
  }

  /// One saved server: whether it works (tested by itself when the menu opens), and Test / Use / Remove.
  Widget _serverCard(SavedServer s) {
    final active = s.url == _active;
    final testing = _testing.contains(s.url);
    final result = _results[s.url];
    final status = _statusOf(testing, result);

    return Container(
      margin: const EdgeInsets.only(bottom: 10),
      decoration: BoxDecoration(
        color: Colors.white,
        borderRadius: BorderRadius.circular(Brand.rCard),
        border: Border.all(color: active ? _maroon : const Color(0xFFE6DADA), width: active ? 1.6 : 1),
      ),
      child: Padding(
        padding: const EdgeInsets.fromLTRB(14, 12, 8, 10),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Padding(padding: const EdgeInsets.only(top: 5), child: _StatusDot(status)),
            const SizedBox(width: 10),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Wrap(spacing: 8, runSpacing: 4, crossAxisAlignment: WrapCrossAlignment.center, children: [
                  Text(s.name, style: const TextStyle(fontWeight: FontWeight.w800, fontSize: 15, color: _ink)),
                  if (active) const _Pill('IN USE', _maroon, _maroonTint),
                ]),
                const SizedBox(height: 2),
                Text(s.url, style: const TextStyle(fontSize: 12, color: _muted)),
              ]),
            ),
            _StatusPill(status),
          ]),
          if (result != null && !testing) ...[
            const SizedBox(height: 8),
            Padding(padding: const EdgeInsets.only(left: 20, right: 6), child: _resultLine(result)),
          ],
          const SizedBox(height: 8),
          Row(children: [
            const SizedBox(width: 14),
            OutlinedButton.icon(
              onPressed: testing ? null : () => _test(s),
              style: OutlinedButton.styleFrom(visualDensity: VisualDensity.compact),
              icon: testing ? const _Spinner() : const Icon(Icons.wifi_tethering, size: 17),
              label: Text(testing ? 'Testing…' : 'Test'),
            ),
            const SizedBox(width: 8),
            if (!active)
              FilledButton.icon(
                onPressed: () => _use(s),
                style: FilledButton.styleFrom(visualDensity: VisualDensity.compact),
                icon: const Icon(Icons.check, size: 17),
                label: const Text('Use this one'),
              ),
            const Spacer(),
            if (_servers.length > 1 && !active)
              IconButton(
                tooltip: 'Remove this server',
                onPressed: () => _confirmDelete(s),
                icon: const Icon(Icons.delete_outline, color: _muted),
              ),
          ]),
        ]),
      ),
    );
  }

  static _Status _statusOf(bool testing, ConnectionTestResult? r) {
    if (testing) return _Status.testing;
    if (r == null) return _Status.untested;
    if (r.ok) return _Status.works;
    if (r.fingerprint != null) return _Status.needsTrust;
    return _Status.fails;
  }

  Future<void> _confirmDelete(SavedServer s) async {
    final yes = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Remove this server?'),
        content: Text('${s.name}\n${s.url}\n\nYou can add it again later.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Remove')),
        ],
      ),
    );
    if (yes == true) await _delete(s);
  }

  Widget _resultLine(ConnectionTestResult r) {
    final color = r.ok ? _green : (r.fingerprint != null ? _amber : _red);
    return Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Icon(r.ok ? Icons.check_circle_outline : (r.fingerprint != null ? Icons.verified_user_outlined : Icons.error_outline),
          size: 16, color: color),
      const SizedBox(width: 6),
      Expanded(
        child: Text(
          r.fingerprint != null ? 'This server needs your OK first. Tap Test to compare its fingerprint with the PC.' : r.message,
          style: TextStyle(fontSize: 12, color: color),
        ),
      ),
    ]);
  }
}

const _maroon = Color(0xFF800000);
const _maroonTint = Color(0xFFF7E8E8);
const _muted = Color(0xFF718096);
const _green = Color(0xFF159477);
const _red = Color(0xFFC0392B);
const _amber = Color(0xFFB7791F);

enum _Status { untested, testing, works, fails, needsTrust }

class _StatusDot extends StatelessWidget {
  final _Status status;
  const _StatusDot(this.status);
  @override
  Widget build(BuildContext context) {
    if (status == _Status.testing) return const _Spinner(size: 10);
    final color = switch (status) {
      _Status.works => _green,
      _Status.fails => _red,
      _Status.needsTrust => _amber,
      _ => const Color(0xFFB8C2CC),
    };
    return Container(width: 10, height: 10, decoration: BoxDecoration(color: color, shape: BoxShape.circle));
  }
}

class _StatusPill extends StatelessWidget {
  final _Status status;
  const _StatusPill(this.status);
  @override
  Widget build(BuildContext context) => switch (status) {
        _Status.works => const _Pill('WORKS', _green, Color(0xFFE6F4EF)),
        _Status.fails => const _Pill('NOT REACHABLE', _red, Color(0xFFFBEAEA)),
        _Status.needsTrust => const _Pill('NEEDS YOUR OK', _amber, Color(0xFFFFF4E5)),
        _Status.testing => const _Pill('CHECKING', _muted, Color(0xFFF1F1F2)),
        _Status.untested => const _Pill('NOT TESTED', _muted, Color(0xFFF1F1F2)),
      };
}

class _Pill extends StatelessWidget {
  final String text;
  final Color color, back;
  const _Pill(this.text, this.color, this.back);
  @override
  Widget build(BuildContext context) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
        decoration: BoxDecoration(color: back, borderRadius: BorderRadius.circular(Brand.rTag)),
        child: Text(text, style: TextStyle(color: color, fontSize: 10, fontWeight: FontWeight.w800, letterSpacing: 0.4)),
      );
}

class _Spinner extends StatelessWidget {
  final double size;
  const _Spinner({this.size = 16});
  @override
  Widget build(BuildContext context) =>
      SizedBox(width: size, height: size, child: const CircularProgressIndicator(strokeWidth: 2));
}
