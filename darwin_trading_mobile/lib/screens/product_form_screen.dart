import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import '../models/inventory_models.dart';
import '../services/api_service.dart';
import '../services/session_guard.dart';
import '../services/text_limits.dart';
import '../services/box_rules.dart';
import '../services/units.dart';
import 'category_dialog.dart';
import 'products_screen.dart' show formatMoney;

/// Add a new product, or edit an existing one when [product] is given.
/// Pops with the saved [Product].
class ProductFormScreen extends StatefulWidget {
  final Product? product;
  const ProductFormScreen({super.key, this.product});

  @override
  State<ProductFormScreen> createState() => _ProductFormScreenState();
}

class _ProductFormScreenState extends State<ProductFormScreen> {
  final _formKey = GlobalKey<FormState>();
  final _name = TextEditingController();
  final _measurement = TextEditingController();
  final _barcode = TextEditingController();
  final _threshold = TextEditingController();
  final _boxSize = TextEditingController();

  List<ProductCategory> _categories = [];
  int? _categoryId;
  bool _loadingCategories = true;
  String? _categoryError;
  bool _autoBarcode = true;
  bool _saving = false;
  String _unit = unitPiece;

  bool get _editing => widget.product != null;

  @override
  void initState() {
    super.initState();
    final p = widget.product;
    if (p != null) {
      _name.text = p.name;
      _measurement.text = p.measurement;
      _barcode.text = p.barcode;
      _threshold.text = qtyNumber(p.lowStockThreshold).replaceAll(',', '');
      _unit = p.unit;
      if (p.boxSize != null) _boxSize.text = qtyNumber(p.boxSize!).replaceAll(',', '');
      _categoryId = p.categoryId;
      _autoBarcode = false;
    }
    _loadCategories();
  }

  @override
  void dispose() {
    _name.dispose();
    _measurement.dispose();
    _barcode.dispose();
    _threshold.dispose();
    _boxSize.dispose();
    super.dispose();
  }

  Future<void> _loadCategories() async {
    setState(() {
      _loadingCategories = true;
      _categoryError = null;
    });
    try {
      final data = await ApiService.getJson('/api/Products/categories');
      if (!mounted) return;
      setState(() {
        _categories = (data as List)
            .map((e) => ProductCategory.fromJson((e as Map).cast<String, dynamic>()))
            .toList();
        _loadingCategories = false;
      });
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() {
        _loadingCategories = false;
        _categoryError = e.message;
      });
    } catch (_) {
      if (!mounted) return;
      setState(() {
        _loadingCategories = false;
        _categoryError = 'Could not load the categories.';
      });
    }
  }

  Future<void> _addCategory() async {
    final created = await showCreateCategoryDialog(context);
    if (created == null || !mounted) return;
    setState(() {
      _categories = [..._categories, created]
        ..sort((a, b) => a.name.toLowerCase().compareTo(b.name.toLowerCase()));
      _categoryId = created.id;
      _categoryError = null;
    });
  }

  Future<void> _scan() async {
    final code = await Navigator.push<String>(
      context,
      MaterialPageRoute(builder: (_) => const _ScanPage()),
    );
    if (code != null && mounted) {
      setState(() => _barcode.text = code);
    }
  }

  Future<void> _save() async {
    if (!(_formKey.currentState?.validate() ?? false)) return;

    final useAuto = !_editing && _autoBarcode;

    // items sold per kilo are never sold by the box
    final box = _unit == unitKilo ? null : parseBoxSize(_boxSize.text);

    // a different box size makes the old box price wrong: say so before it is cleared
    final p = widget.product;
    if (p != null && boxPriceWillClear(p.boxSize, box, p.boxPrice)) {
      final ok = await showDialog<bool>(
        context: context,
        builder: (ctx) => AlertDialog(
          title: const Text('Box price will be cleared'),
          content: Text('The box price ₱${formatMoney(p.boxPrice!)} will be cleared. '
              'An Admin must set a new one before boxes can be sold.\n\nSave anyway?'),
          actions: [
            TextButton(onPressed: () => Navigator.pop(ctx, false), child: const Text('Cancel')),
            FilledButton(onPressed: () => Navigator.pop(ctx, true), child: const Text('Save anyway')),
          ],
        ),
      );
      if (ok != true || !mounted) return;
    }

    setState(() => _saving = true);
    try {
      final body = {
        'name': _name.text.trim(),
        'categoryId': _categoryId,
        'measurement': _measurement.text.trim(),
        'barcode': useAuto ? null : _barcode.text.trim(),
        'lowStockThreshold': parseQty(_threshold.text) ?? 0,
        'unit': _unit,
        // 0 = not sold by the box
        'boxSize': box ?? 0,
      };

      final data = _editing
          ? await ApiService.putJson('/api/Products/${widget.product!.id}', body)
          : await ApiService.postJson('/api/Products', body);

      final saved = Product.fromJson((data as Map).cast<String, dynamic>());
      if (mounted) Navigator.pop(context, saved);
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() => _saving = false);
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(
        content: Text(e.message),
        duration: const Duration(seconds: 5),
      ));
    } catch (_) {
      if (!mounted) return;
      setState(() => _saving = false);
      ScaffoldMessenger.of(context).showSnackBar(const SnackBar(
          content: Text('Something went wrong. Please try again.')));
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(title: Text(_editing ? 'Edit product' : 'New product')),
      body: Form(
        key: _formKey,
        child: ListView(
          padding: const EdgeInsets.all(18),
          children: [
            TextFormField(
              controller: _name,
              maxLength: TextLimits.productName,
              textCapitalization: TextCapitalization.words,
              decoration: const InputDecoration(
                labelText: 'Product name',
                prefixIcon: Icon(Icons.inventory_2_outlined),
                counterText: '',
              ),
              validator: (v) =>
                  (v == null || v.trim().isEmpty)
                      ? 'Enter the product name.'
                      : tooLong('The product name', v, TextLimits.productName),
            ),
            const SizedBox(height: 14),
            if (_loadingCategories)
              const Padding(
                padding: EdgeInsets.symmetric(vertical: 14),
                child: Center(child: CircularProgressIndicator()),
              )
            else if (_categoryError != null)
              Row(children: [
                Expanded(child: Text(_categoryError!)),
                TextButton(onPressed: _loadCategories, child: const Text('Retry')),
              ])
            else if (_categories.isEmpty)
              const Text(
                'No categories yet. Create the first one below.',
                style: TextStyle(color: Color(0xFFC0392B)),
              )
            else
              DropdownButtonFormField<int>(
                value: _categoryId,
                isExpanded: true,
                decoration: const InputDecoration(
                  labelText: 'Category',
                  prefixIcon: Icon(Icons.category_outlined),
                ),
                items: _categories
                    .map((c) => DropdownMenuItem<int>(
                          value: c.id,
                          child: Text(c.name, overflow: TextOverflow.ellipsis),
                        ))
                    .toList(),
                onChanged: (v) => setState(() => _categoryId = v),
                validator: (v) => v == null ? 'Choose a category.' : null,
              ),
            Align(
              alignment: Alignment.centerLeft,
              child: TextButton.icon(
                onPressed: _loadingCategories ? null : _addCategory,
                icon: const Icon(Icons.add, size: 18),
                label: const Text('New category'),
              ),
            ),
            const SizedBox(height: 14),
            TextFormField(
              controller: _measurement,
              maxLength: TextLimits.measurement,
              decoration: const InputDecoration(
                labelText: 'Measurement / size (optional)',
                helperText: 'Each size is its own item, e.g. 10mm x 6m',
                prefixIcon: Icon(Icons.straighten),
                counterText: '',
              ),
              validator: (v) => tooLong('The measurement', v ?? '', TextLimits.measurement),
            ),
            const SizedBox(height: 18),
            if (!_editing)
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Generate the barcode automatically'),
                subtitle: const Text(
                    'Turn off to scan or type the manufacturer barcode instead.'),
                value: _autoBarcode,
                onChanged: (v) => setState(() => _autoBarcode = v),
              ),
            if (_editing || !_autoBarcode) ...[
              const SizedBox(height: 6),
              TextFormField(
                controller: _barcode,
                maxLength: TextLimits.barcode,
                inputFormatters: [
                  FilteringTextInputFormatter.allow(RegExp(r'[A-Za-z0-9-]')),
                ],
                decoration: InputDecoration(
                  labelText: 'Barcode',
                  prefixIcon: const Icon(Icons.qr_code_2),
                  counterText: '',
                  suffixIcon: IconButton(
                    tooltip: 'Scan',
                    icon: const Icon(Icons.qr_code_scanner),
                    onPressed: _scan,
                  ),
                ),
                validator: (v) =>
                    (v == null || v.trim().isEmpty)
                        ? 'Enter or scan the barcode.'
                        : tooLong('The barcode', v, TextLimits.barcode),
              ),
            ],
            const SizedBox(height: 14),
            const Text('Sold', style: TextStyle(fontSize: 12, color: Color(0xFF69788A))),
            const SizedBox(height: 6),
            SegmentedButton<String>(
              segments: const [
                ButtonSegment(value: unitPiece, label: Text('Per piece')),
                ButtonSegment(value: unitKilo, label: Text('Per kilo')),
              ],
              selected: {_unit},
              onSelectionChanged: _saving
                  ? null
                  : (sel) => setState(() {
                        _unit = sel.first;
                        // a whole-number alert stays valid; drop the decimals going back to pieces
                        if (_unit == unitPiece) {
                          final v = parseQty(_threshold.text);
                          if (v != null) _threshold.text = v.truncate().toString();
                        }
                      }),
            ),
            if (_editing)
              const Padding(
                padding: EdgeInsets.only(top: 4),
                child: Text('Can only change while the item has no stock, deliveries or sales.',
                    style: TextStyle(fontSize: 11, color: Color(0xFF8290A0))),
              ),
            const SizedBox(height: 14),
            TextFormField(
              key: ValueKey('threshold-$_unit'),
              controller: _threshold,
              keyboardType: TextInputType.numberWithOptions(decimal: _unit == unitKilo),
              inputFormatters: [
                _unit == unitKilo
                    ? FilteringTextInputFormatter.allow(RegExp(r'^\d{0,7}(\.\d{0,3})?'))
                    : FilteringTextInputFormatter.digitsOnly,
                LengthLimitingTextInputFormatter(11),
              ],
              decoration: InputDecoration(
                labelText: _unit == unitKilo ? 'Low stock alert at (kg)' : 'Low stock alert at (pieces)',
                helperText: 'You are warned when the stock reaches this number.',
                prefixIcon: const Icon(Icons.warning_amber_rounded),
              ),
              validator: (v) {
                if (v == null || v.isEmpty) return 'Enter a number (0 for no alert).';
                final n = parseQty(v);
                if (n == null || n < 0 || n > 1000000) return 'Enter a number from 0 to 1,000,000.';
                if (n > 0) return qtyProblem(n, _unit);
                return null;
              },
            ),
            if (_unit == unitPiece) ...[
              const SizedBox(height: 14),
              TextFormField(
                controller: _boxSize,
                keyboardType: TextInputType.number,
                inputFormatters: [
                  FilteringTextInputFormatter.digitsOnly,
                  LengthLimitingTextInputFormatter(6),
                ],
                decoration: const InputDecoration(
                  labelText: 'Pieces in a box (optional)',
                  helperText: 'Fill in when this item is also sold by the box. '
                      'Changing it clears the box price.',
                  helperMaxLines: 2,
                  prefixIcon: Icon(Icons.inventory_outlined),
                ),
                validator: (v) => boxSizeProblem(parseBoxSize(v ?? ''), _unit),
              ),
            ],
            const SizedBox(height: 22),
            FilledButton.icon(
              onPressed: (_saving || _categories.isEmpty) ? null : _save,
              icon: _saving
                  ? const SizedBox(
                      width: 18,
                      height: 18,
                      child: CircularProgressIndicator(strokeWidth: 2, color: Colors.white))
                  : const Icon(Icons.check),
              label: Text(_editing ? 'Save changes' : 'Add product'),
              style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(54)),
            ),
          ],
        ),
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