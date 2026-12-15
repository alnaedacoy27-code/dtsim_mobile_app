import 'dart:async';
import 'package:flutter/material.dart';
import '../services/brand.dart';
import 'package:flutter/services.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import '../models/delivery_models.dart';
import '../models/inventory_models.dart';
import '../services/units.dart';
import '../services/api_service.dart';
import '../services/session_guard.dart';
import '../services/text_limits.dart';
import '../services/live_sync.dart' show deliveriesChanged;
import 'products_screen.dart' show formatMoney;

const _ink = Color(0xFF181C20);

class DeliveryDetailScreen extends StatefulWidget {
  final int batchId;
  const DeliveryDetailScreen({super.key, required this.batchId});

  @override
  State<DeliveryDetailScreen> createState() => _DeliveryDetailScreenState();
}

class _DeliveryDetailScreenState extends State<DeliveryDetailScreen> {
  BatchDetail? _b;
  bool _loading = true;
  bool _busy = false;
  String? _error;

  @override
  void initState() {
    super.initState();
    deliveriesChanged.addListener(_onRemoteChange);
    _load();
  }

  @override
  void dispose() {
    deliveriesChanged.removeListener(_onRemoteChange);
    super.dispose();
  }

  void _onRemoteChange() {
    if (!_busy) _load(showSpinner: false);
  }

  void _toast(String text) {
    if (!mounted) return;
    ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(text)));
  }

  Future<void> _load({bool showSpinner = true}) async {
    if (showSpinner) {
      setState(() {
        _loading = true;
        _error = null;
      });
    }

    try {
      final data = await ApiService.getJson('/api/Deliveries/${widget.batchId}');
      if (!mounted) return;
      setState(() {
        _b = BatchDetail.fromJson((data as Map).cast<String, dynamic>());
        _loading = false;
        _error = null;
      });
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() {
        _loading = false;
        _error = e.message;
      });
    } catch (_) {
      if (!mounted) return;
      setState(() {
        _loading = false;
        _error = 'Something went wrong. Please try again.';
      });
    }
  }

  Future<void> _run(Future<void> Function() action) async {
    setState(() => _busy = true);
    try {
      await action();
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      _toast(e.message);
    } catch (_) {
      _toast('Something went wrong. Please try again.');
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<bool> _confirm(String title, String message, String action) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(title),
        content: Text(message),
        actions: [
          TextButton(
              onPressed: () => Navigator.pop(ctx, false),
              child: const Text('Cancel')),
          FilledButton(
              onPressed: () => Navigator.pop(ctx, true), child: Text(action)),
        ],
      ),
    );
    return ok == true;
  }

  Future<void> _addItem() async {
    final product = await Navigator.push<Product>(
      context,
      MaterialPageRoute(builder: (_) => const _ProductPickerPage()),
    );
    if (product == null || !mounted) return;

    // Already in this batch? Open that line instead, like the desktop does, so
    // picking the item again never replaces its quantity without showing it.
    final already = _b?.items.where((i) => i.productId == product.id).firstOrNull;
    if (already != null) {
      ScaffoldMessenger.of(context).showSnackBar(const SnackBar(
          content: Text('This item is already in the batch. Update its line.')));
      // a batch from before ordering was removed: its lines are not changed here
      if (_b!.isChecking) return;
      return _editItem(already);
    }

    final saved = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _ItemSheet(
        batchId: widget.batchId,
        productId: product.id,
        unit: product.unit,
        title: product.measurement.isEmpty
            ? product.name
            : '${product.name} · ${product.measurement}',
        defaultPrice: product.sellingPrice,
        boxSize: product.boxSize,
        allowWeight: !(_b?.isChecking ?? false),
      ),
    );
    if (saved == true) {
      deliveriesChanged.value++;
      _load(showSpinner: false);
    }
  }

  Future<void> _editItem(DeliveryItem item) async {
    final saved = await showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _ItemSheet(
        batchId: widget.batchId,
        productId: item.productId,
        unit: item.unit,
        title: item.title,
        existing: item,
        boxSize: item.boxSize,
        allowWeight: !(_b?.isChecking ?? false),
      ),
    );
    if (saved == true) {
      deliveriesChanged.value++;
      _load(showSpinner: false);
    }
  }

  Future<void> _removeItem(DeliveryItem item) async {
    final checking = _b?.isChecking ?? false;
    if (!await _confirm(
        checking ? 'Nothing arrived?' : 'Remove item',
        checking
            ? 'Nothing of ${item.title} arrived? The line is taken off this delivery.'
            : 'Remove ${item.title} from this batch?',
        'Remove')) {
      return;
    }
    await _run(() async {
      await ApiService.deleteJson(
          '/api/Deliveries/${widget.batchId}/items/${item.id}');
      deliveriesChanged.value++;
      await _load(showSpinner: false);
    });
  }

  Future<void> _send() async {
    final b = _b!;
    final goesBack = b.items.where((i) => i.qtyOver + i.qtyDamaged + i.qtyWrong > 0).length;
    if (!await _confirm(
      'Send to inventory',
      'This adds ${b.items.length} item${b.items.length == 1 ? '' : 's'} '
          'to your stock and locks the batch.'
          '${goesBack > 0 ? ' Over, damaged and wrong items on $goesBack line${goesBack == 1 ? '' : 's'} go back to the supplier.' : ''}'
          ' This cannot be undone.',
      'Send',
    )) {
      return;
    }
    await _run(() async {
      await ApiService.postJson('/api/Deliveries/${widget.batchId}/send');
      deliveriesChanged.value++;
      _toast('Batch sent to inventory.');
      await _load(showSpinner: false);
    });
  }

  Future<void> _deleteDraft() async {
    final checking = _b?.isChecking ?? false;
    if (!await _confirm(
        checking ? 'Delete delivery' : 'Delete draft',
        checking
            ? 'Delete this delivery? The order stays as it is, and you can start a new delivery from it.'
            : 'Delete this draft batch and everything in it?',
        'Delete')) {
      return;
    }
    await _run(() async {
      await ApiService.deleteJson('/api/Deliveries/${widget.batchId}');
      deliveriesChanged.value++;
      if (mounted) Navigator.pop(context);
    });
  }

  @override
  Widget build(BuildContext context) {
    final b = _b;

    return Scaffold(
      appBar: AppBar(
        title: Text(b?.batchNo ?? 'Delivery'),
        actions: [
          if (b != null && b.isDraft)
            PopupMenuButton<String>(
              onSelected: (v) {
                if (v == 'delete') _deleteDraft();
              },
              itemBuilder: (_) => [
                PopupMenuItem(
                    value: 'delete',
                    child: Text(b.isChecking ? 'Delete delivery' : 'Delete draft')),
              ],
            ),
        ],
      ),
      bottomNavigationBar: (b != null && b.isDraft)
          ? SafeArea(
              child: Padding(
                padding: const EdgeInsets.fromLTRB(18, 8, 18, 10),
                child: Row(children: [
                  Expanded(
                    child: OutlinedButton.icon(
                      onPressed: _busy ? null : _addItem,
                      icon: const Icon(Icons.add),
                      label: const Text('Add item'),
                      style: OutlinedButton.styleFrom(
                          minimumSize: const Size.fromHeight(50)),
                    ),
                  ),
                  const SizedBox(width: 12),
                  Expanded(
                    child: FilledButton.icon(
                      onPressed: (_busy || b.items.isEmpty) ? null : _send,
                      icon: const Icon(Icons.send_outlined),
                      label: const Text('Send'),
                      style: FilledButton.styleFrom(
                          minimumSize: const Size.fromHeight(50)),
                    ),
                  ),
                ]),
              ),
            )
          : null,
      body: _body(),
    );
  }

  Widget _body() {
    if (_loading) return const Center(child: CircularProgressIndicator());

    if (_error != null || _b == null) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(30),
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            Text(_error ?? 'Batch not found.', textAlign: TextAlign.center),
            const SizedBox(height: 12),
            OutlinedButton.icon(
              onPressed: _load,
              icon: const Icon(Icons.refresh),
              label: const Text('Try again'),
            ),
          ]),
        ),
      );
    }

    final b = _b!;
    final color = b.isChecking
        ? const Color(0xFF2B6CB0)
        : b.isDraft
            ? const Color(0xFFD58A20)
            : const Color(0xFF159477);

    return RefreshIndicator(
      onRefresh: () => _load(showSpinner: false),
      child: ListView(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.all(18),
        children: [
          Card(
            child: Padding(
              padding: const EdgeInsets.all(18),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(children: [
                    Expanded(
                      child: Text(b.companyName,
                          style: const TextStyle(
                              fontSize: 19,
                              fontWeight: FontWeight.w800,
                              color: _ink)),
                    ),
                    Container(
                      padding: const EdgeInsets.symmetric(
                          horizontal: 10, vertical: 4),
                      decoration: BoxDecoration(
                        color: color.withAlpha(30),
                        borderRadius: BorderRadius.circular(Brand.rTag),
                      ),
                      child: Text(b.isChecking ? 'CHECKING' : b.isDraft ? 'DRAFT' : 'SENT',
                          style: TextStyle(
                              color: color,
                              fontSize: 10,
                              fontWeight: FontWeight.w800)),
                    ),
                  ]),
                  if (b.companyAddress.isNotEmpty) ...[
                    const SizedBox(height: 2),
                    Text(b.companyAddress,
                        style: const TextStyle(color: Color(0xFF69788A))),
                  ],
                  const Divider(height: 26),
                  _row('Delivery date', fmtDate(b.deliveryDate)),
                  _row('Contact', b.contact),
                  if (b.createdBy != null) _row('Created by', b.createdBy!),
                  if (b.sentBy != null) _row('Sent by', b.sentBy!),
                  const Divider(height: 26),
                  _row('Total cost', '₱${formatMoney(b.totalCost)}'),
                  _row('Expected profit', '₱${formatMoney(b.expectedProfit)}'),
                ],
              ),
            ),
          ),
          const SizedBox(height: 18),
          Text('Items (${b.items.length})',
              style: const TextStyle(
                  fontSize: 18, fontWeight: FontWeight.w800, color: _ink)),
          const SizedBox(height: 8),
          if (b.isChecking && b.items.isNotEmpty)
            const Padding(
              padding: EdgeInsets.only(bottom: 8),
              child: Text(
                'Tap each item to check it against the order: what arrived, and anything over, damaged or wrong.',
                style: TextStyle(color: Color(0xFF69788A), fontSize: 12),
              ),
            ),
          if (b.items.isEmpty)
            Padding(
              padding: const EdgeInsets.all(30),
              child: Text(
                b.isDraft
                    ? 'No items yet. Tap “Add item” to scan or search a product.'
                    : 'This batch has no items.',
                textAlign: TextAlign.center,
                style: const TextStyle(color: Color(0xFF8290A0)),
              ),
            )
          else
            ...b.items.map(_itemCard),
        ],
      ),
    );
  }

  Widget _itemCard(DeliveryItem i) {
    final b = _b!;
    final packWord = i.isKilo ? 'sack' : 'pack';
    final qtyText = i.byPack
        ? '${qtyNumber(i.enteredQty)} $packWord${i.enteredQty == 1 ? '' : 's'} × ${formatQty(i.packSize, i.unit)} = ${formatQty(i.qty, i.unit)}'
        : formatQty(i.qty, i.unit);
    final costText = i.byPack
        ? '₱${formatMoney(i.enteredCost)} per $packWord'
        : '₱${formatMoney(i.enteredCost)} per ${perUnit(i.unit)}';

    // what goes back to the supplier for this line
    final note = i.qtyOver + i.qtyDamaged + i.qtyWrong > 0 ? checkNote(i) : null;
    final arrivedText = b.isChecking ? 'Arrived ${formatQty(i.qty, i.unit)}' : qtyText;

    // bought by weight (on the phone or the PC): the kilos on the receipt, the price per kilo,
    // and what that makes one piece cost, as the server saved them
    final details = i.byWeight
        ? '${formatQty(i.qty, i.unit)}, bought by weight\n'
            '${weightCostText(i.enteredCost, i.weightKg!, i.lineCost, i.costPrice)}\n'
            'Sells ₱${formatMoney(i.sellingPrice)}  ·  Profit ₱${formatMoney(i.expectedProfit)}'
        : '$arrivedText\nCost $costText  ·  Sells ₱${formatMoney(i.sellingPrice)}\n'
            'Line ₱${formatMoney(i.lineCost)}  ·  Profit ₱${formatMoney(i.expectedProfit)}';

    return Card(
      child: ListTile(
        onTap: !b.isDraft || b.isChecking ? null : () => _editItem(i),
        contentPadding: const EdgeInsets.symmetric(horizontal: 14, vertical: 6),
        title: Text(i.title, style: const TextStyle(fontWeight: FontWeight.w700)),
        subtitle: Text('$details${note == null ? '' : '\n$note'}'),
        isThreeLine: true,
        trailing: b.isDraft
            ? IconButton(
                tooltip: b.isChecking ? 'Nothing arrived' : 'Remove',
                icon: Icon(b.isChecking ? Icons.remove_shopping_cart_outlined : Icons.delete_outline),
                onPressed: _busy ? null : () => _removeItem(i),
              )
            : null,
      ),
    );
  }

  Widget _row(String label, String value) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 4),
        child: Row(
          mainAxisAlignment: MainAxisAlignment.spaceBetween,
          children: [
            Text(label, style: const TextStyle(color: Color(0xFF69788A))),
            const SizedBox(width: 16),
            Flexible(
              child: Text(value,
                  textAlign: TextAlign.right,
                  style: const TextStyle(fontWeight: FontWeight.w600)),
            ),
          ],
        ),
      );
}

// ---------------------------------------------------------------------------
// Product picker: search by name / barcode / size, or scan
// ---------------------------------------------------------------------------
class _ProductPickerPage extends StatefulWidget {
  const _ProductPickerPage();
  @override
  State<_ProductPickerPage> createState() => _ProductPickerPageState();
}

class _ProductPickerPageState extends State<_ProductPickerPage> {
  final _search = TextEditingController();
  Timer? _debounce;
  List<Product> _items = [];
  bool _loading = true;
  String? _error;
  int _requestId = 0;

  @override
  void initState() {
    super.initState();
    _query('');
  }

  @override
  void dispose() {
    _debounce?.cancel();
    _search.dispose();
    super.dispose();
  }

  Future<void> _query(String text, {bool autoPick = false}) async {
    final id = ++_requestId;
    setState(() {
      _loading = true;
      _error = null;
    });

    try {
      final data = await ApiService.getJson('/api/Products', query: {
        if (text.isNotEmpty) 'search': text,
        'stock': 'all',
        'page': '1',
        'pageSize': '40',
      });
      final page = ProductPage.fromJson((data as Map).cast<String, dynamic>());
      if (!mounted || id != _requestId) return;

      if (autoPick && page.items.length == 1) {
        Navigator.pop(context, page.items.first);
        return;
      }
      setState(() {
        _items = page.items;
        _loading = false;
      });
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      if (!mounted || id != _requestId) return;
      setState(() {
        _loading = false;
        _error = e.message;
      });
    } catch (_) {
      if (!mounted || id != _requestId) return;
      setState(() {
        _loading = false;
        _error = 'Something went wrong. Please try again.';
      });
    }
  }

  Future<void> _scan() async {
    final code = await Navigator.push<String>(
      context,
      MaterialPageRoute(builder: (_) => const _ScanPage()),
    );
    if (code != null && mounted) {
      _search.text = code;
      _query(code, autoPick: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: const Text('Choose product'),
        actions: [
          IconButton(onPressed: _scan, icon: const Icon(Icons.qr_code_scanner)),
        ],
      ),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(18, 12, 18, 8),
            child: TextField(
              controller: _search,
              inputFormatters: [LengthLimitingTextInputFormatter(TextLimits.search)],
              autofocus: false,
              onChanged: (v) {
                _debounce?.cancel();
                _debounce = Timer(const Duration(milliseconds: 250),
                    () => _query(v.trim()));
              },
              decoration: const InputDecoration(
                hintText: 'Search name, barcode or size',
                prefixIcon: Icon(Icons.search),
              ),
            ),
          ),
          Expanded(
            child: _loading
                ? const Center(child: CircularProgressIndicator())
                : _error != null
                    ? Center(child: Text(_error!, textAlign: TextAlign.center))
                    : _items.isEmpty
                        ? const Center(child: Text('No products match.'))
                        : ListView.builder(
                            padding: const EdgeInsets.fromLTRB(18, 4, 18, 24),
                            itemCount: _items.length,
                            itemBuilder: (_, i) {
                              final p = _items[i];
                              return Card(
                                child: ListTile(
                                  onTap: () => Navigator.pop(context, p),
                                  title: Text(
                                    p.measurement.isEmpty
                                        ? p.name
                                        : '${p.name} · ${p.measurement}',
                                    style: const TextStyle(
                                        fontWeight: FontWeight.w700),
                                  ),
                                  subtitle: Text(
                                      '${p.categoryName}  ·  ${p.barcode}\nOn hand: ${formatQty(p.qtyOnHand, p.unit)}'),
                                  isThreeLine: true,
                                  trailing: const Icon(Icons.add_circle_outline),
                                ),
                              );
                            },
                          ),
          ),
        ],
      ),
    );
  }
}

class _ScanPage extends StatelessWidget {
  const _ScanPage();
  @override
  Widget build(BuildContext context) => Scaffold(
        appBar: AppBar(title: const Text('Scan barcode')),
        body: MobileScanner(onDetect: (capture) {
          final code = capture.barcodes.firstOrNull?.rawValue;
          if (code != null && code.isNotEmpty) Navigator.pop(context, code);
        }),
      );
}

// ---------------------------------------------------------------------------
// Item sheet: quantity, cost (per piece, per pack, or by weight) and selling price
// ---------------------------------------------------------------------------
class _ItemSheet extends StatefulWidget {
  final int batchId;
  final int productId;
  final String title;
  final double? defaultPrice;
  final DeliveryItem? existing;

  const _ItemSheet({
    required this.batchId,
    required this.productId,
    required this.title,
    this.unit = unitPiece,
    this.defaultPrice,
    this.existing,
    this.boxSize,
    this.allowWeight = true,
  });

  /// 'piece' or 'kilo': kilos take weights with 3 decimals, and a pack is a sack of N kg.
  final String unit;

  /// Pieces in one box when the item is sold by the box: "per pack" starts at that size.
  final double? boxSize;

  /// "By weight (per kilo)" is offered for items sold per piece, and not in a delivery being checked.
  final bool allowWeight;

  @override
  State<_ItemSheet> createState() => _ItemSheetState();
}

class _ItemSheetState extends State<_ItemSheet> {
  // The same limits as the desktop delivery screen.
  static const _maxQty = 999999;
  static const _maxPack = 100000;
  static const _maxMoney = 9999999.99;

  final _qty = TextEditingController();
  final _pack = TextEditingController();
  final _weight = TextEditingController();
  final _cost = TextEditingController();
  final _price = TextEditingController();

  /// 'piece', 'pack' or 'kilo' (an item sold per piece, bought by weight).
  String _mode = 'piece';
  bool get _byPack => _mode == 'pack';
  bool get _byWeight => _mode == 'kilo';

  bool _saving = false;

  /// What this supplier charged last time, for each kind of line: per piece or
  /// pack, and by weight. The lock compares like with like (price per kilo for
  /// a by-weight line, cost per piece for the others), the same as the server.
  LastPrice? _lastEach;
  LastPrice? _lastKilo;
  LastPrice? get _last => _byWeight ? _lastKilo : _lastEach;

  /// Like the desktop: the cost is locked to what this supplier charged last
  /// time, until the user says the supplier really changed its price. Saving a
  /// changed cost then needs an Admin's or the Superadmin's approval (the
  /// server asks for it when the signed-in user is not one).
  bool _unlocked = false;
  bool get _locked => _last != null && !_unlocked;

  /// This line already has a different cost of the same kind, approved when it
  /// was saved: it stays as it is (locked) until it is unlocked and approved again.
  bool get _keptApproved {
    final e = widget.existing;
    final last = _last;
    if (e == null || last == null || priceLockKind(e.costMode) != priceLockKind(_mode)) return false;
    return (priceLockValue(e.costMode, e.costPrice, e.enteredCost) - last.lockValue).abs() > 0.00005;
  }

  /// By weight is only for an item sold per piece, in a delivery that is not being checked.
  bool get _weightOffered => !_kilo && widget.allowWeight;

  @override
  void initState() {
    super.initState();
    final e = widget.existing;
    if (e != null) {
      _showLine(e);
      _price.text = _num(e.sellingPrice);
    } else if (widget.defaultPrice != null && widget.defaultPrice! > 0) {
      _price.text = _num(widget.defaultPrice!);
    }
    _loadLastPrice();
  }

  @override
  void dispose() {
    _qty.dispose();
    _pack.dispose();
    _weight.dispose();
    _cost.dispose();
    _price.dispose();
    super.dispose();
  }

  // puts this line's own way of costing back into the boxes
  void _showLine(DeliveryItem e) {
    _mode = e.byWeight ? 'kilo' : (e.byPack ? 'pack' : 'piece');
    _qty.text = qtyNumber(e.enteredQty).replaceAll(',', '');
    _pack.text = e.byPack ? qtyNumber(e.packSize).replaceAll(',', '') : '';
    _weight.text = e.byWeight ? qtyNumber(e.weightKg!).replaceAll(',', '') : '';
    _cost.text = _num(e.enteredCost);
  }

  // puts what this supplier charged last time (mode, pack size, cost) into the boxes
  void _showLast(LastPrice last) {
    if (priceLockKind(last.costMode) == 'kilo') {
      _mode = 'kilo';
      _pack.text = '';
    } else {
      _mode = last.costMode == 'pack' ? 'pack' : 'piece';
      _pack.text = _byPack && last.packSize > 0 && (_kilo || last.packSize > 1)
          ? qtyNumber(last.packSize).replaceAll(',', '')
          : '';
    }
    _cost.text = _num(last.enteredCost);
  }

  /// Per piece, per pack, or by weight. Switching between by weight and the
  /// others compares with a different earlier delivery, so the cost starts again
  /// from that one (or from this line, when it was saved that way).
  void _setMode(String mode) {
    if (mode == _mode) return;
    if (priceLockKind(mode) == priceLockKind(_mode)) {
      if (_locked) {
        ScaffoldMessenger.of(context).showSnackBar(const SnackBar(
            content: Text('The cost is locked. Tap “Price changed?” first to switch between per piece and per pack.')));
        return;
      }
      setState(() {
        _mode = mode;
        _fillPackFromBox();
      });
      return;
    }
    setState(() {
      final typedQty = _qty.text;
      _mode = mode;
      _unlocked = false;
      final e = widget.existing;
      final last = _last;
      if (e != null && priceLockKind(e.costMode) == priceLockKind(mode)) {
        _showLine(e);
      } else if (last != null) {
        _showLast(last);
      } else {
        _cost.text = '';
      }
      _qty.text = typedQty;
      // with nothing to lock to, the choice that was tapped stays
      if (!_locked) _mode = mode;
      _fillPackFromBox();
    });
  }

  // an item sold by the box usually comes in packs of the same size
  void _fillPackFromBox() {
    final box = widget.boxSize;
    if (_byPack && !_kilo && !_locked && _pack.text.trim().isEmpty && box != null && box >= 2) {
      _pack.text = qtyNumber(box).replaceAll(',', '');
    }
  }

  String _num(double v) =>
      v == v.roundToDouble() ? v.toStringAsFixed(0) : v.toString();

  // per-piece cost keeps up to 4 decimals (at least 2), like the desktop
  static String _cost4(double v) {
    var t = v.toStringAsFixed(4);
    while (t.endsWith('0') && t.split('.')[1].length > 2) {
      t = t.substring(0, t.length - 1);
    }
    final parts = t.split('.');
    final whole = parts[0].replaceAllMapped(RegExp(r'\B(?=(\d{3})+(?!\d))'), (m) => ',');
    return '₱$whole.${parts[1]}';
  }

  bool get _kilo => isKiloUnit(widget.unit);
  String get _per => perUnit(widget.unit);
  String get _packWord => _kilo ? 'sack' : 'pack';

  String _describe(bool byPack, double pack, double entered, double perPiece) => byPack
      ? '₱${formatMoney(entered)} per $_packWord of ${formatQty(pack, widget.unit)} (${_cost4(perPiece)} per $_per)'
      : '${_cost4(perPiece)} per $_per';

  String _lastText(LastPrice l) => priceLockKind(l.costMode) == 'kilo'
      ? '₱${formatMoney(l.enteredCost)} per kilo'
      : _describe(l.costMode == 'pack', l.packSize, l.enteredCost, l.costPrice);

  // kind 'kilo': the last line bought by weight; 'each': the last piece or pack line
  Future<LastPrice?> _fetchLast(String kind) async {
    try {
      final data = await ApiService.getJson(
          '/api/Deliveries/${widget.batchId}/last-price/${widget.productId}',
          query: {'mode': kind == 'kilo' ? 'kilo' : 'each'});
      final map = (data as Map).cast<String, dynamic>();
      if (map['found'] == false) return null;
      return LastPrice.fromJson(map);
    } catch (_) {
      // The hint is optional; saving still works without it (the server checks the lock).
      return null;
    }
  }

  Future<void> _loadLastPrice() async {
    final each = await _fetchLast('each');
    final kilo = _weightOffered ? await _fetchLast('kilo') : null;
    if (!mounted) return;
    setState(() {
      _lastEach = each;
      _lastKilo = kilo;
      // a new line starts "By weight" when this supplier only ever sent the item by weight (tubular, for example)
      if (widget.existing == null &&
          _mode == 'piece' &&
          startLockKind(_weightOffered, each != null, kilo != null) == 'kilo') {
        _mode = 'kilo';
      }
      final last = _last;
      if (widget.existing == null && last != null) {
        // Start from what this supplier charged last time.
        _showLast(last);
        if (last.sellingPrice > 0) _price.text = _num(last.sellingPrice);
      }
    });
  }

  Future<void> _unlock() async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text("Supplier's price changed?"),
        content: const Text(
            'Only unlock the cost if the supplier really changed its price. '
            'An Admin or the Superadmin must approve it, and it is recorded in the audit trail.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Unlock cost')),
        ],
      ),
    );
    if (ok == true && mounted) setState(() => _unlocked = true);
  }

  double get _q => parseQty(_qty.text) ?? 0;
  double get _k => _byPack ? (parseQty(_pack.text) ?? 0) : 1;
  double get _w => parseQty(_weight.text) ?? 0;
  double get _c => double.tryParse(_cost.text) ?? 0;
  double get _p => double.tryParse(_price.text) ?? 0;

  // cost of ONE piece, rounded to 4 decimals like the server
  double get _unit => _byWeight
      ? weightUnitCost(_q, _w, _c)
      : _byPack && _k > 0
          ? (_c / _k * 10000).roundToDouble() / 10000
          : _c;

  String? _validate() {
    if (_byWeight) {
      // the pieces received, the total kilos on the receipt and the price of one kilo
      if (_q <= 0) return 'Enter the number of pieces received.';
      if (_w <= 0) return 'Enter the total kilos from the receipt.';
      if (_c <= 0) return 'Enter the price per kilo.';
      final problem = weightProblem(_q, _w, _c) ??
          qtyProblem(_q, unitPiece) ??
          qtyProblem(_w, unitKilo);
      if (problem != null) return problem;
      if (_p <= 0) return 'Enter the selling price per piece.';
      if (_c > _maxMoney || _p > _maxMoney) return 'Prices can be at most ₱9,999,999.99.';
      if (_unit < 0.0001) return 'The cost per piece is too small. Check the kilos and the price per kilo.';
      return null;
    }
    if (_q <= 0) {
      return _byPack
          ? 'Enter the number of ${_packWord}s.'
          : (_kilo ? 'Enter the weight in kilos.' : 'Enter a quantity greater than zero.');
    }
    if (_q > _maxQty) return 'The quantity can be at most 999,999.';
    if (_byPack) {
      if (_q != _q.truncateToDouble()) return 'Enter whole ${_packWord}s (1, 2, 3...).';
      if (_kilo) {
        if (_k <= 0) return 'Enter how many kilos are in one sack.';
        final p = qtyProblem(_k, widget.unit);
        if (p != null) return p;
      } else {
        if (_k < 2) return 'Enter how many pieces are in one pack (2 or more).';
        if (_k > _maxPack) return 'A pack can hold at most 100,000 pieces.';
      }
    } else {
      final p = qtyProblem(_q, widget.unit);
      if (p != null) return p;
    }
    final total = _q * _k;
    if (_kilo && ((total * 1000).round() - total * 1000).abs() > 1e-6) {
      return 'The total weight must be to the gram (3 decimals).';
    }
    if (total > _maxQty) return 'The total can be at most 999,999.';
    if (_c <= 0) return _byPack ? 'Enter the cost of one $_packWord.' : 'Enter the cost of one $_per.';
    if (_p <= 0) return 'Enter the selling price per $_per.';
    if (_c > _maxMoney || _p > _maxMoney) return 'Prices can be at most ₱9,999,999.99.';
    if (_unit < 0.0001) return 'The cost per $_per is too small. Check the ${_kilo ? 'kilos' : 'pieces'} in 1 $_packWord.';
    return null;
  }

  /// Asks for an Admin's or the Superadmin's login to approve the price change.
  /// Returns null when cancelled. [problem] is shown when the last try failed.
  Future<({String username, String password})?> _askApproval(String? problem) =>
      _askPriceApproval(context, problem);

  Future<void> _save({
    bool confirmed = false,
    bool lowPriceOk = false,
    ({String username, String password})? approval,
  }) async {
    final problem = _validate();
    if (problem != null) {
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(problem)));
      return;
    }

    // Same check as the desktop: selling at or below cost needs a yes.
    if (!lowPriceOk && _p <= _unit) {
      final ok = await showDialog<bool>(
        context: context,
        builder: (ctx) => AlertDialog(
          title: const Text('Price not above cost'),
          content: Text('The selling price per $_per (₱${formatMoney(_p)}) is not higher '
              'than the cost per $_per (${_cost4(_unit)}). Add it anyway?'),
          actions: [
            TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
            FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Add anyway')),
          ],
        ),
      );
      if (ok != true || !mounted) return;
    }

    setState(() => _saving = true);
    try {
      await ApiService.postJson('/api/Deliveries/${widget.batchId}/items', {
        'productId': widget.productId,
        'quantity': _q,
        'costMode': _mode,
        'packSize': _k,
        if (_byWeight) 'weightKg': _w,
        'enteredCost': _c,
        'price': _p,
        'costChangeConfirmed': confirmed || _unlocked,
        if (approval != null) 'approverUsername': approval.username,
        if (approval != null) 'approverPassword': approval.password,
      });
      if (mounted) Navigator.pop(context, true);
    } on SessionExpiredException {
      if (mounted) {
        Navigator.pop(context);
        handleSessionExpired(context);
      }
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() => _saving = false);

      if (e.code == 'PRICE_LOCKED') {
        // The supplier's price was recorded meanwhile (for example on the desktop).
        final last = _last;
        final ok = await showDialog<bool>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: const Text('Supplier price changed'),
            content: Text(
              last == null
                  ? e.message
                  : 'This supplier last charged ${_lastText(last)} (${last.batchNo}). '
                      'The ${_byWeight ? 'price per kilo' : 'cost'} you entered is different. Use the new cost?',
            ),
            actions: [
              TextButton(
                  onPressed: () => Navigator.pop(ctx, false),
                  child: const Text('Cancel')),
              FilledButton(
                  onPressed: () => Navigator.pop(ctx, true),
                  child: const Text('Use new cost')),
            ],
          ),
        );
        if (ok == true && mounted) _save(confirmed: true, lowPriceOk: true);
        return;
      }

      if (e.code == 'APPROVAL_NEEDED' || e.code == 'APPROVAL_FAILED') {
        // The signed-in user is not an Admin: ask one to approve, then save again.
        final login = await _askApproval(e.code == 'APPROVAL_FAILED' ? e.message : null);
        if (login != null && mounted) _save(confirmed: true, lowPriceOk: true, approval: login);
        return;
      }

      ScaffoldMessenger.of(context)
          .showSnackBar(SnackBar(content: Text(e.message)));
    } catch (_) {
      if (!mounted) return;
      setState(() => _saving = false);
      ScaffoldMessenger.of(context).showSnackBar(const SnackBar(
          content: Text('Something went wrong. Please try again.')));
    }
  }

  @override
  Widget build(BuildContext context) {
    final pieces = ((_q * _k) * 1000).roundToDouble() / 1000;
    // by weight: the whole weight is paid for (kilos × price per kilo), the same as the server
    final lineCost = _byWeight
        ? weightLineCost(_w, _c)
        : ((_byPack ? _q * _c : pieces * _c) * 100).roundToDouble() / 100;
    final profit = (pieces * _p * 100).roundToDouble() / 100 - lineCost;
    final margin = _p > 0 ? (_p - _unit) / _p * 100 : 0.0;
    final showPreview = _byWeight
        ? _p > 0 && weightProblem(_q, _w, _c) == null
        : _q > 0 && _c > 0 && _p > 0 && (!_byPack || (_kilo ? _k > 0 : _k >= 2));
    final last = _last;
    // a by-weight line is locked on its price per kilo; the others on the cost
    final what = _byWeight ? 'Price per kilo' : 'Cost';

    final money = [
      FilteringTextInputFormatter.allow(RegExp(r'^\d{0,7}(\.\d{0,2})?')),
    ];
    // whole packs / pieces, or a weight to the gram when loose kilos
    final digits = [
      (_kilo && !_byPack)
          ? FilteringTextInputFormatter.allow(RegExp(r'^\d{0,6}(\.\d{0,3})?'))
          : FilteringTextInputFormatter.digitsOnly,
      LengthLimitingTextInputFormatter(10),
    ];

    final String lockText;
    if (last == null && _byWeight) {
      lockText = 'First delivery of this item by weight from this supplier: enter the price per kilo.';
    } else if (last == null) {
      lockText = 'First delivery of this item from this supplier: enter its cost ('
          '${_kilo ? 'per kilo, or per sack' : _weightOffered ? 'per piece, or per pack / box, or by weight' : 'per piece, or per pack / box'}).';
    } else if (_locked && _keptApproved) {
      lockText = '$what is locked at the price already approved for this batch. '
          'This supplier charged ${_lastText(last)} before (${last.batchNo}).';
    } else if (_locked) {
      lockText = '$what is locked at ${_lastText(last)}: '
          'what this supplier charged (${last.batchNo}).';
    } else {
      lockText = '$what unlocked. This supplier charged ${_lastText(last)} before. '
          'An Admin must approve the change; it is recorded in the audit trail.';
    }

    return SingleChildScrollView(
      padding: EdgeInsets.fromLTRB(
          20, 4, 20, 20 + MediaQuery.of(context).viewInsets.bottom),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(widget.title,
              style: const TextStyle(
                  fontSize: 18, fontWeight: FontWeight.w800, color: _ink)),
          const SizedBox(height: 8),
          // cost lock note, worded like the desktop
          Container(
            padding: const EdgeInsets.fromLTRB(12, 10, 6, 10),
            decoration: BoxDecoration(
              color: _locked ? const Color(0xFFFFF6E5) : const Color(0xFFF2F5F8),
              borderRadius: BorderRadius.circular(Brand.rControl),
            ),
            child: Row(children: [
              Icon(
                  _locked
                      ? Icons.lock_outline
                      : (last == null ? Icons.info_outline : Icons.lock_open),
                  size: 18,
                  color: _locked ? const Color(0xFFB7791F) : const Color(0xFF718096)),
              const SizedBox(width: 8),
              Expanded(
                child: Text(lockText,
                    style: const TextStyle(fontSize: 12, color: Color(0xFF4A5568))),
              ),
              if (_locked)
                TextButton(onPressed: _unlock, child: const Text('Price changed?')),
            ]),
          ),
          const SizedBox(height: 14),
          SegmentedButton<String>(
            showSelectedIcon: false,
            segments: [
              ButtonSegment(value: 'piece', label: Text(_kilo ? 'Per kilo' : 'Per piece')),
              ButtonSegment(value: 'pack', label: Text(_kilo ? 'Per sack' : 'Per pack / box')),
              // only for an item sold per piece: the supplier charges by the kilo, the shop counts pieces
              if (_weightOffered || _byWeight)
                const ButtonSegment(value: 'kilo', label: Text('By weight (per kilo)')),
            ],
            selected: {_mode},
            // a by-weight line in a delivery being checked is not changed here (the server refuses it)
            onSelectionChanged: !_weightOffered && _byWeight
                ? null
                : (_locked && _kilo)
                    ? null
                    : (s) => _setMode(s.first),
          ),
          const SizedBox(height: 14),
          TextField(
            controller: _qty,
            keyboardType: TextInputType.numberWithOptions(decimal: _kilo && !_byPack),
            inputFormatters: digits,
            onChanged: (_) => setState(() {}),
            decoration: InputDecoration(
                labelText: _byWeight
                    ? 'Pieces received'
                    : _byPack
                        ? 'Quantity (${_packWord}s)'
                        : (_kilo ? 'Weight (kg)' : 'Quantity (pieces)')),
          ),
          if (_byWeight) ...[
            const SizedBox(height: 12),
            // the kilos on the supplier's receipt; never locked (only the price per kilo is)
            TextField(
              controller: _weight,
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              inputFormatters: [
                FilteringTextInputFormatter.allow(RegExp(r'^\d{0,6}(\.\d{0,3})?')),
                LengthLimitingTextInputFormatter(10),
              ],
              onChanged: (_) => setState(() {}),
              decoration: const InputDecoration(labelText: 'Total kilos'),
            ),
          ],
          if (_byPack) ...[
            const SizedBox(height: 12),
            TextField(
              controller: _pack,
              readOnly: _locked,
              keyboardType: TextInputType.numberWithOptions(decimal: _kilo),
              inputFormatters: [
                _kilo
                    ? FilteringTextInputFormatter.allow(RegExp(r'^\d{0,6}(\.\d{0,3})?'))
                    : FilteringTextInputFormatter.digitsOnly,
                LengthLimitingTextInputFormatter(10),
              ],
              onChanged: (_) => setState(() {}),
              decoration: InputDecoration(
                labelText: _kilo ? 'Kilos in 1 sack' : 'Pieces in 1 pack',
                suffixIcon: _locked ? const Icon(Icons.lock_outline, size: 18) : null,
              ),
            ),
          ],
          const SizedBox(height: 12),
          TextField(
            controller: _cost,
            readOnly: _locked,
            keyboardType: const TextInputType.numberWithOptions(decimal: true),
            inputFormatters: money,
            onChanged: (_) => setState(() {}),
            decoration: InputDecoration(
              labelText: _byWeight
                  ? 'Price per kilo'
                  : _byPack
                      ? 'Cost price (per $_packWord)'
                      : 'Cost price (per $_per)',
              prefixText: '₱ ',
              suffixIcon: _locked ? const Icon(Icons.lock_outline, size: 18) : null,
            ),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _price,
            keyboardType: const TextInputType.numberWithOptions(decimal: true),
            inputFormatters: money,
            onChanged: (_) => setState(() {}),
            decoration: InputDecoration(
              labelText: 'Selling price per $_per (VAT included)',
              prefixText: '₱ ',
            ),
          ),
          if (showPreview) ...[
            const SizedBox(height: 14),
            Container(
              padding: const EdgeInsets.all(12),
              decoration: BoxDecoration(
                color: const Color(0xFFFCF2F2),
                borderRadius: BorderRadius.circular(Brand.rControl),
              ),
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                _previewRow(_kilo ? 'Kilos into stock' : 'Pieces into stock',
                    _byPack
                        ? '${qtyNumber(_q)} × ${qtyNumber(_k)} = ${formatQty(pieces, widget.unit)}'
                        : formatQty(pieces, widget.unit)),
                if (_byPack) _previewRow('Each $_per costs', _cost4(_unit)),
                if (_byWeight)
                  // the same numbers the server saves (and the PC shows)
                  Padding(
                    padding: const EdgeInsets.symmetric(vertical: 2),
                    child: Text(weightCostText(_c, _w, lineCost, _unit),
                        style: const TextStyle(fontWeight: FontWeight.w700)),
                  )
                else
                  _previewRow('Line cost', '₱${formatMoney(lineCost)}'),
                _previewRow('Expected profit',
                    '₱${formatMoney(profit)}  (${margin.toStringAsFixed(1)}% margin)'),
              ]),
            ),
            if (profit < 0)
              const Padding(
                padding: EdgeInsets.only(top: 6),
                child: Text('The selling price is lower than the cost.',
                    style: TextStyle(color: Color(0xFFC0392B), fontSize: 12)),
              ),
          ],
          const SizedBox(height: 18),
          FilledButton.icon(
            onPressed: _saving ? null : () => _save(),
            icon: _saving
                ? const SizedBox(
                    width: 18,
                    height: 18,
                    child: CircularProgressIndicator(
                        strokeWidth: 2, color: Colors.white))
                : const Icon(Icons.check),
            label: Text(widget.existing == null ? 'Add to batch' : 'Update item'),
            style:
                FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
          ),
        ],
      ),
    );
  }

  Widget _previewRow(String label, String value) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 2),
        child: Row(
          mainAxisAlignment: MainAxisAlignment.spaceBetween,
          children: [
            Text(label, style: const TextStyle(color: Color(0xFF586068))),
            Text(value, style: const TextStyle(fontWeight: FontWeight.w700)),
          ],
        ),
      );
}
/// Asks for an Admin's or the Superadmin's login to approve a supplier price
/// change. Returns null when cancelled. [problem] is shown when the last try failed.
Future<({String username, String password})?> _askPriceApproval(BuildContext context, String? problem) {
  final user = TextEditingController();
  final pass = TextEditingController();
  return showDialog<({String username, String password})>(
    context: context,
    builder: (ctx) => AlertDialog(
      title: const Text('Admin approval'),
      content: Column(mainAxisSize: MainAxisSize.min, children: [
        const Text('An Admin or the Superadmin must approve this supplier price change.'),
        if (problem != null) ...[
          const SizedBox(height: 8),
          Text(problem, style: const TextStyle(color: Color(0xFFC53030))),
        ],
        const SizedBox(height: 8),
        TextField(
          controller: user,
          inputFormatters: [LengthLimitingTextInputFormatter(TextLimits.username)],
          autofocus: true,
          decoration: const InputDecoration(labelText: "Admin's username"),
        ),
        TextField(
          controller: pass,
          inputFormatters: [LengthLimitingTextInputFormatter(TextLimits.password)],
          obscureText: true,
          decoration: const InputDecoration(labelText: "Admin's password"),
        ),
      ]),
      actions: [
        TextButton(onPressed: () => Navigator.pop(ctx), child: const Text('Cancel')),
        FilledButton(
          onPressed: () => Navigator.pop(ctx, (username: user.text.trim(), password: pass.text)),
          child: const Text('Approve'),
        ),
      ],
    ),
  );
}

