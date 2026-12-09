import 'package:flutter/material.dart';
import '../services/api_service.dart';
import '../services/brand.dart';

/// "Locked out? Unlock with a code": get a 6-digit code by text or email, then type it to end the
/// wait after too many wrong passwords. The same as the desktop's log-in screen.
Future<bool> showUnlockSheet(BuildContext context, String username) async {
  final done = await showModalBottomSheet<bool>(
    context: context,
    isScrollControlled: true,
    showDragHandle: true,
    builder: (_) => _UnlockSheet(username: username),
  );
  return done == true;
}

class _UnlockSheet extends StatefulWidget {
  const _UnlockSheet({required this.username});
  final String username;
  @override
  State<_UnlockSheet> createState() => _UnlockSheetState();
}

class _UnlockSheetState extends State<_UnlockSheet> {
  final _code = TextEditingController();
  bool _busy = false;
  String _message = '';
  bool _isError = false;

  Future<void> _run(Future<UnlockReply> Function() call, {bool closeOnOk = false}) async {
    setState(() {
      _busy = true;
      _message = '';
    });
    final reply = await call();
    if (!mounted) return;
    setState(() {
      _busy = false;
      _message = reply.message;
      _isError = !reply.ok;
    });
    if (reply.ok && closeOnOk) Navigator.of(context).pop(true);
  }

  void _request(String channel) => _run(() => ApiService.requestUnlock(widget.username, channel));

  void _confirm() {
    final code = _code.text.trim();
    if (!RegExp(r'^[0-9]{6}$').hasMatch(code)) {
      setState(() {
        _message = 'Type the 6 digits from the text or email.';
        _isError = true;
      });
      return;
    }
    _run(() => ApiService.confirmUnlock(widget.username, code), closeOnOk: true);
  }

  @override
  void dispose() {
    _code.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: EdgeInsets.fromLTRB(24, 0, 24, 24 + MediaQuery.of(context).viewInsets.bottom),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          const Text('Unlock with a code',
              style: TextStyle(fontSize: 22, fontWeight: FontWeight.w800, color: Brand.maroon)),
          const SizedBox(height: 6),
          Text("Get a code for '${widget.username}' by text or email, then type it below.",
              style: const TextStyle(color: Brand.muted, fontSize: 14)),
          const SizedBox(height: 18),
          Row(
            children: [
              Expanded(
                child: FilledButton.icon(
                  onPressed: _busy ? null : () => _request('sms'),
                  style: FilledButton.styleFrom(backgroundColor: Brand.maroon, minimumSize: const Size.fromHeight(48)),
                  icon: const Icon(Icons.sms_outlined),
                  label: const Text('Text me'),
                ),
              ),
              const SizedBox(width: 12),
              Expanded(
                child: OutlinedButton.icon(
                  onPressed: _busy ? null : () => _request('email'),
                  style: OutlinedButton.styleFrom(foregroundColor: Brand.maroon, minimumSize: const Size.fromHeight(48)),
                  icon: const Icon(Icons.email_outlined),
                  label: const Text('Email me'),
                ),
              ),
            ],
          ),
          const SizedBox(height: 18),
          TextField(
            controller: _code,
            keyboardType: TextInputType.number,
            maxLength: 6,
            onSubmitted: (_) => _busy ? null : _confirm(),
            decoration: const InputDecoration(labelText: 'Unlock code (6 digits)', prefixIcon: Icon(Icons.pin_outlined)),
          ),
          if (_message.isNotEmpty)
            Padding(
              padding: const EdgeInsets.only(bottom: 10),
              child: Text(_message,
                  style: TextStyle(color: _isError ? Brand.alert : Colors.green.shade700, fontSize: 14)),
            ),
          FilledButton(
            onPressed: _busy ? null : _confirm,
            style: FilledButton.styleFrom(backgroundColor: Brand.maroon, minimumSize: const Size.fromHeight(50)),
            child: _busy
                ? const SizedBox(height: 20, width: 20, child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white))
                : const Text('Unlock', style: TextStyle(fontWeight: FontWeight.w700)),
          ),
        ],
      ),
    );
  }
}
