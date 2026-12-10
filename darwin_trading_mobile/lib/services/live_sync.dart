import 'dart:async';
import 'package:flutter/foundation.dart';
import 'api_service.dart';

/// Bumped when products, categories or stock change in the system.
final ValueNotifier<int> productsChanged = ValueNotifier<int>(0);

/// Bumped when delivery batches or their items change in the system.
final ValueNotifier<int> deliveriesChanged = ValueNotifier<int>(0);

/// Bumped when suppliers are added or edited (on the phone or the desktop).
final ValueNotifier<int> suppliersChanged = ValueNotifier<int>(0);

/// Which notifiers to bump for the tables that changed ('*' = everything, after a restore).
/// Returns a subset of {'products', 'deliveries', 'suppliers'}.
Set<String> notifiersFor(List<String> modules) {
  final out = <String>{};
  for (final m in modules) {
    switch (m) {
      case '*':
        out.addAll(const {'products', 'deliveries', 'suppliers'});
      case 'products':
      case 'categories':
      case 'supplier_returns':
        out.add('products');
      case 'deliveries':
      case 'delivery_items':
      case 'purchase_orders': // orders to receive (sent, closed or cancelled on the desktop)
      case 'purchase_order_items':
        out.add('deliveries');
      case 'suppliers':
        out.add('suppliers');
    }
  }
  return out;
}

/// Asks the server every few seconds which tables changed (the same change feed the
/// desktop uses) and tells the screens to reload only then.
class LiveSync {
  static const _interval = Duration(seconds: 5);

  static Timer? _timer;
  static int? _since;
  static bool _busy = false;
  static VoidCallback? _onSessionExpired;

  static void start({required VoidCallback onSessionExpired}) {
    _onSessionExpired = onSessionExpired;
    _timer?.cancel();
    _poll();
    _timer = Timer.periodic(_interval, (_) => _poll());
  }

  /// Pause (app in the background). Keeps the last position in the feed so
  /// changes that happened meanwhile are noticed when polling resumes.
  static void stop() {
    _timer?.cancel();
    _timer = null;
  }

  /// Stop and forget everything (sign out).
  static void reset() {
    stop();
    _since = null;
  }

  static Future<void> _poll() async {
    if (_busy) return;
    _busy = true;
    try {
      final data =
          await ApiService.getJson('/api/Live/changes?since=${_since ?? -1}') as Map;

      if (_since != null) {
        final modules = ((data['modules'] as List?) ?? const [])
            .map((m) => m.toString())
            .toList();
        final bump = notifiersFor(modules);
        if (bump.contains('products')) productsChanged.value++;
        if (bump.contains('deliveries')) deliveriesChanged.value++;
        if (bump.contains('suppliers')) suppliersChanged.value++;
      }

      final top = data['top'];
      if (top is num) _since = top.toInt();
    } on SessionExpiredException {
      stop();
      _onSessionExpired?.call();
    } catch (_) {
      // Offline or server busy: try again at the next tick.
    } finally {
      _busy = false;
    }
  }
}
