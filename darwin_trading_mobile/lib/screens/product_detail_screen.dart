import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import '../services/brand.dart';
import '../models/inventory_models.dart';
import '../services/api_service.dart';
import '../services/box_rules.dart';
import '../services/local_store.dart';
import '../services/session_guard.dart';
import '../services/text_limits.dart';
import '../services/live_sync.dart' show productsChanged;
import '../services/units.dart';
import 'product_form_screen.dart';
import 'products_screen.dart' show formatMoney;

class ProductDetailScreen extends StatefulWidget {
  final Product product;
  const ProductDetailScreen({super.key, required this.product});

  @override
  State<ProductDetailScreen> createState() => _ProductDetailScreenState();
}

class _ProductDetailScreenState extends State<ProductDetailScreen> {
  late Product _product;
  List<StockMovement> _movements = [];
  bool _loading = true;
  String? _error;

  @override
  void initState() {
    super.initState();
    _product = widget.product;
    productsChanged.addListener(_onRemoteChange);
    _load();
  }

  @override
  void dispose() {
    productsChanged.removeListener(_onRemoteChange);
    super.dispose();
  }

  void _onRemoteChange() => _load(showSpinner: false);

  Future<void> _load({bool showSpinner = true}) async {
    if (showSpinner) {
      setState(() {
        _loading = true;
        _error = null;
      });
    }

    try {
      final data = await ApiService.getJson('/api/Products/${_product.id}');
      final map = (data as Map).cast<String, dynamic>();
      if (!mounted) return;
      setState(() {
        _product =
            Product.fromJson((map['product'] as Map).cast<String, dynamic>());
        _movements = ((map['movements'] as List?) ?? [])
            .map((e) =>
                StockMovement.fromJson((e as Map).cast<String, dynamic>()))
            .toList();
        _loading = false;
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

  Future<void> _edit() async {
    final saved = await Navigator.push<Product>(
      context,
      MaterialPageRoute(builder: (_) => ProductFormScreen(product: _product)),
    );
    if (saved == null || !mounted) return;

    setState(() => _product = saved);
    productsChanged.value++; // refresh the dashboard numbers
    ScaffoldMessenger.of(context)
        .showSnackBar(const SnackBar(content: Text('Product updated.')));
    _load();
  }

  Future<void> _changeBoxPrice() async {
    final saved = await showModalBottomSheet<Product>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _BoxPriceSheet(product: _product),
    );
    if (!mounted) return;
    if (saved == null) {
      _load(showSpinner: false); // it may have changed meanwhile
      return;
    }
    setState(() => _product = saved);
    productsChanged.value++;
    ScaffoldMessenger.of(context)
        .showSnackBar(const SnackBar(content: Text('Box price saved.')));
    _load(showSpinner: false);
  }

  Color get _statusColor {
    switch (_product.status) {
      case 'out':
        return const Color(0xFFC0392B);
      case 'low':
        return const Color(0xFFD58A20);
      default:
        return const Color(0xFF159477);
    }
  }

  String get _statusLabel {
    switch (_product.status) {
      case 'out':
        return 'Out of stock';
      case 'low':
        return 'Low stock';
      default:
        return 'In stock';
    }
  }

  @override
  Widget build(BuildContext context) {
    final p = _product;

    return Scaffold(
      appBar: AppBar(
        title: const Text('Product details'),
        actions: [
          IconButton(
            tooltip: 'Edit product',
            onPressed: _edit,
            icon: const Icon(Icons.edit_outlined),
          ),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: _load,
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
                    Text(p.name,
                        style: const TextStyle(
                            fontSize: 20,
                            fontWeight: FontWeight.w800,
                            color: Color(0xFF181C20))),
                    if (p.measurement.isNotEmpty) ...[
                      const SizedBox(height: 2),
                      Text(p.measurement,
                          style: const TextStyle(color: Color(0xFF69788A))),
                    ],
                    const SizedBox(height: 16),
                    Row(
                      crossAxisAlignment: CrossAxisAlignment.end,
                      children: [
                        Text(qtyNumber(p.qtyOnHand),
                            style: TextStyle(
                                fontSize: 38,
                                fontWeight: FontWeight.w800,
                                color: _statusColor)),
                        const SizedBox(width: 8),
                        Flexible(
                          child: Padding(
                          padding: const EdgeInsets.only(bottom: 8),
                          child: Text('${p.isKilo ? 'kg ' : ''}on hand · $_statusLabel',
                              style: TextStyle(
                                  color: _statusColor,
                                  fontWeight: FontWeight.w600)),
                        ),
                        ),
                      ],
                    ),
                    const Divider(height: 28),
                    _row('Category', p.categoryName),
                    _row('Barcode', p.barcode),
                    _row('Sold', p.isKilo ? 'Per kilo' : 'Per piece'),
                    _row('Selling price', formatMoney(p.sellingPrice) + (p.isKilo ? ' per kg' : '')),
                    _row('Low stock alert at', formatQty(p.lowStockThreshold, p.unit)),
                    if (p.boxSize != null && !p.isKilo) ...[
                      _row(boxLabel(p.boxSize!), boxPriceText(p.boxPrice, formatMoney)),
                      if (boxDearerThanPieces(p.boxPrice, p.boxSize, p.sellingPrice))
                        const Padding(
                          padding: EdgeInsets.only(bottom: 4),
                          child: Row(children: [
                            Icon(Icons.warning_amber_rounded, size: 16, color: Color(0xFFC0392B)),
                            SizedBox(width: 6),
                            Expanded(
                              child: Text(boxDearerWarning,
                                  style: TextStyle(color: Color(0xFFC0392B), fontWeight: FontWeight.w600)),
                            ),
                          ]),
                        ),
                      Align(
                        alignment: Alignment.centerRight,
                        child: TextButton.icon(
                          onPressed: _changeBoxPrice,
                          icon: const Icon(Icons.sell_outlined, size: 18),
                          label: const Text('Change box price'),
                        ),
                      ),
                    ],
                  ],
                ),
              ),
            ),
            const SizedBox(height: 18),
            const Text('Stock movements',
                style: TextStyle(
                    fontSize: 18,
                    fontWeight: FontWeight.w800,
                    color: Color(0xFF181C20))),
            const SizedBox(height: 4),
            const Text('Latest 30 changes to this item',
                style: TextStyle(fontSize: 12, color: Color(0xFF8290A0))),
            const SizedBox(height: 10),
            if (_loading)
              const Padding(
                padding: EdgeInsets.all(30),
                child: Center(child: CircularProgressIndicator()),
              )
            else if (_error != null)
              Column(children: [
                Text(_error!, textAlign: TextAlign.center),
                const SizedBox(height: 10),
                OutlinedButton.icon(
                  onPressed: _load,
                  icon: const Icon(Icons.refresh),
                  label: const Text('Try again'),
                ),
              ])
            else if (_movements.isEmpty)
              const Padding(
                padding: EdgeInsets.all(30),
                child: Text('No stock movements recorded yet.',
                    textAlign: TextAlign.center),
              )
            else
              ..._movements.map(_movementTile),
          ],
        ),
      ),
    );
  }

  Widget _row(String label, String value) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 5),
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

  Widget _movementTile(StockMovement m) {
    late final String label;
    late final IconData icon;

    switch (m.type) {
      case 'delivery_in':
        label = 'Delivery received';
        icon = Icons.local_shipping_outlined;
        break;
      case 'sale_out':
        label = 'Sale';
        icon = Icons.point_of_sale;
        break;
      case 'loss_out':
        label = 'Loss';
        icon = Icons.report_gmailerrorred_outlined;
        break;
      case 'damaged_out':
        label = 'Damaged / rusted (to supplier)';
        icon = Icons.report_problem_outlined;
        break;
      case 'returned_in':
        label = 'Replaced by the supplier';
        icon = Icons.assignment_return_outlined;
        break;
      default:
        label = 'Adjustment';
        icon = Icons.tune;
    }

    final positive = m.qtyChange >= 0;
    final color =
        positive ? const Color(0xFF159477) : const Color(0xFFC0392B);

    return Card(
      child: ListTile(
        leading: IconTile(icon: icon, color: color, background: color.withAlpha(30), iconSize: 20),
        title: Text(label, style: const TextStyle(fontWeight: FontWeight.w700)),
        subtitle: Text(
          '${_formatDate(m.createdAt)}${m.user == null ? '' : '  ·  ${m.user}'}',
        ),
        trailing: Column(
          mainAxisAlignment: MainAxisAlignment.center,
          crossAxisAlignment: CrossAxisAlignment.end,
          children: [
            Text('${positive ? '+' : ''}${qtyNumber(m.qtyChange)}',
                style: TextStyle(
                    fontSize: 17, fontWeight: FontWeight.w800, color: color)),
            Text('bal. ${qtyNumber(m.balanceAfter)}',
                style: const TextStyle(fontSize: 10, color: Color(0xFF8290A0))),
          ],
        ),
      ),
    );
  }

  String _formatDate(DateTime d) {
    String two(int n) => n.toString().padLeft(2, '0');
    return '${d.year}-${two(d.month)}-${two(d.day)} ${two(d.hour)}:${two(d.minute)}';
  }
}
/// Change the box price of an item sold by the box. The same rules and approval as the desktop
/// (BoxPriceDialog): above zero, never more than the pieces one by one, asks first when it is not higher than
/// the cost of the pieces, and an Admin or the Superadmin approves. Pops with the saved [Product].
class _BoxPriceSheet extends StatefulWidget {
  final Product product;
  const _BoxPriceSheet({required this.product});

  @override
  State<_BoxPriceSheet> createState() => _BoxPriceSheetState();
}

class _BoxPriceSheetState extends State<_BoxPriceSheet> {
  final _price = TextEditingController();
  final _user = TextEditingController();
  final _pass = TextEditingController();
  late bool _needApproval;
  bool _saving = false;
  String? _error;

  Product get _p => widget.product;
  double get _size => _p.boxSize!;

  @override
  void initState() {
    super.initState();
    _needApproval = !approvesOwnPriceChange(LocalStore.role);
    if (_p.boxPrice != null) _price.text = _p.boxPrice!.toStringAsFixed(2);
  }

  @override
  void dispose() {
    _price.dispose();
    _user.dispose();
    _pass.dispose();
    super.dispose();
  }

  double? get _typed => double.tryParse(_price.text.trim().replaceAll(',', '').replaceAll('₱', ''));

  Future<void> _save({bool confirmedAtOrBelowCost = false}) async {
    final p = _typed;
    String? problem = p == null ? 'Type the box price in numbers.' : boxPriceProblem(p, _size, _p.sellingPrice);
    if (problem == null && _p.boxPrice != null && (p! * 100).round() == (_p.boxPrice! * 100).round()) {
      problem = 'That is already the box price.';
    }
    if (problem == null && _needApproval && (_user.text.trim().isEmpty || _pass.text.isEmpty)) {
      problem = "Enter the Admin's username and password.";
    }
    if (problem != null) {
      setState(() => _error = problem);
      return;
    }

    setState(() {
      _saving = true;
      _error = null;
    });
    try {
      final data = await ApiService.changeBoxPrice(
        _p.id,
        expectedBoxSize: _size,
        expectedOld: _p.boxPrice,
        newPrice: p!,
        confirmedAtOrBelowCost: confirmedAtOrBelowCost,
        approverUsername: _needApproval ? _user.text.trim() : null,
        approverPassword: _needApproval ? _pass.text : null,
      );
      if (!mounted) return;
      Navigator.pop(context, Product.fromJson((data as Map).cast<String, dynamic>()));
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() => _saving = false);
      if (e.code == 'AT_OR_BELOW_COST') {
        final ok = await showDialog<bool>(
          context: context,
          builder: (ctx) => AlertDialog(
            title: const Text('Box price'),
            content: Text(e.message),
            actions: [
              TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
              FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Save anyway')),
            ],
          ),
        );
        if (ok == true && mounted) await _save(confirmedAtOrBelowCost: true);
        return;
      }
      setState(() {
        if (e.code == 'APPROVAL_NEEDED' || e.code == 'APPROVAL_FAILED') _needApproval = true;
        if (e.code == 'APPROVAL_FAILED') _pass.clear();
        _error = e.message;
      });
    } catch (_) {
      if (!mounted) return;
      setState(() {
        _saving = false;
        _error = 'Something went wrong. Please try again.';
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final p = _p;
    final typed = _typed;
    final perPiece = typed == null ? '' : boxPerPieceText(typed, _size, formatMoney);
    return Padding(
      padding: EdgeInsets.fromLTRB(20, 0, 20, 20 + MediaQuery.of(context).viewInsets.bottom),
      child: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const Text('Change box price',
                style: TextStyle(fontSize: 18, fontWeight: FontWeight.w800, color: Color(0xFF181C20))),
            const SizedBox(height: 4),
            Text('${p.measurement.isEmpty ? p.name : '${p.name} · ${p.measurement}'} (${boxLabel(_size).toLowerCase()})',
                style: const TextStyle(fontWeight: FontWeight.w600)),
            const SizedBox(height: 6),
            Text('Box price now: ${p.boxPrice == null ? 'not set' : '₱${formatMoney(p.boxPrice!)}'}'
                '   ·   Piece price ₱${formatMoney(p.sellingPrice)}',
                style: const TextStyle(fontSize: 12, color: Color(0xFF69788A))),
            Text('The most a box may cost: ₱${formatMoney(mostABoxMayCost(_size, p.sellingPrice))} (the pieces one by one).',
                style: const TextStyle(fontSize: 12, color: Color(0xFF69788A))),
            const SizedBox(height: 14),
            TextField(
              controller: _price,
              autofocus: true,
              enabled: !_saving,
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              decoration: const InputDecoration(
                labelText: 'New box price (VAT incl.)',
                prefixText: '₱ ',
              ),
              onChanged: (_) => setState(() {}),
            ),
            if (perPiece.isNotEmpty) ...[
              const SizedBox(height: 6),
              Text(perPiece, style: const TextStyle(color: Color(0xFF69788A))),
            ],
            if (_needApproval) ...[
              const SizedBox(height: 14),
              const Text('An Admin or the Superadmin must approve this box price change.'),
              TextField(
                controller: _user,
                inputFormatters: [LengthLimitingTextInputFormatter(TextLimits.username)],
                enabled: !_saving,
                decoration: const InputDecoration(labelText: "Admin's username"),
              ),
              TextField(
                controller: _pass,
                inputFormatters: [LengthLimitingTextInputFormatter(TextLimits.password)],
                enabled: !_saving,
                obscureText: true,
                decoration: const InputDecoration(labelText: "Admin's password"),
              ),
            ],
            if (_error != null) ...[
              const SizedBox(height: 10),
              Text(_error!, style: const TextStyle(color: Color(0xFFC53030))),
            ],
            const SizedBox(height: 16),
            FilledButton.icon(
              onPressed: _saving ? null : () => _save(),
              icon: _saving
                  ? const SizedBox(
                      width: 18,
                      height: 18,
                      child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white))
                  : const Icon(Icons.check),
              label: const Text('Save box price'),
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(52)),
            ),
          ],
        ),
      ),
    );
  }
}
