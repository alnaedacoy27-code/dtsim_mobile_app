import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import '../models/inventory_models.dart';
import '../services/api_service.dart';
import '../services/brand.dart';
import '../services/session_guard.dart';
import '../services/units.dart';

/// Takes damaged or rusted stock out, to go back to the supplier (the desktop's Supplier Returns).
/// Returns true when it was saved.
Future<bool?> showMarkDamagedSheet(BuildContext context, Product product) =>
    showModalBottomSheet<bool>(
      context: context,
      isScrollControlled: true,
      showDragHandle: true,
      builder: (_) => _MarkDamagedSheet(product: product),
    );

class _Batch {
  final int itemId;
  final String batchNo;
  final String company;
  final double left;
  final DateTime date;
  _Batch(this.itemId, this.batchNo, this.company, this.left, this.date);
}

class _Supplier {
  final int id;
  final String label;
  _Supplier(this.id, this.label);
}

class _MarkDamagedSheet extends StatefulWidget {
  final Product product;
  const _MarkDamagedSheet({required this.product});

  @override
  State<_MarkDamagedSheet> createState() => _MarkDamagedSheetState();
}

class _MarkDamagedSheetState extends State<_MarkDamagedSheet> {
  final _qty = TextEditingController();
  final _note = TextEditingController();

  bool _loading = true;
  bool _saving = false;
  String? _error;
  String _unit = unitPiece;
  double _stock = 0;
  List<_Batch> _batches = [];
  List<_Supplier> _suppliers = [];

  /// index into _batches, or -1 = not from a listed delivery
  int _from = -1;
  int? _supplierId;
  String _reason = 'damaged';

  @override
  void initState() {
    super.initState();
    _unit = widget.product.unit;
    _stock = widget.product.qtyOnHand;
    _load();
  }

  @override
  void dispose() {
    _qty.dispose();
    _note.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    try {
      final data = (await ApiService.getJson('/api/Products/${widget.product.id}/damaged') as Map)
          .cast<String, dynamic>();
      if (!mounted) return;
      setState(() {
        _unit = normalizeUnit(data['unit']);
        _stock = (data['qtyOnHand'] as num?)?.toDouble() ?? 0;
        _batches = ((data['batches'] as List?) ?? []).map((e) {
          final m = (e as Map).cast<String, dynamic>();
          return _Batch(
            (m['itemId'] as num).toInt(),
            (m['batchNo'] ?? '').toString(),
            (m['companyName'] ?? '').toString(),
            (m['qtyRemaining'] as num?)?.toDouble() ?? 0,
            DateTime.tryParse((m['deliveryDate'] ?? '').toString()) ?? DateTime(2000),
          );
        }).toList();
        _suppliers = ((data['suppliers'] as List?) ?? []).map((e) {
          final m = (e as Map).cast<String, dynamic>();
          final addr = (m['companyAddress'] ?? '').toString();
          return _Supplier((m['id'] as num).toInt(),
              (m['companyName'] ?? '').toString() + (addr.isEmpty ? '' : ' · $addr'));
        }).toList();
        _from = _batches.isEmpty ? -1 : 0;
        _loading = false;
      });
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      if (mounted) setState(() { _loading = false; _error = e.message; });
    } catch (_) {
      if (mounted) setState(() { _loading = false; _error = 'Could not load the deliveries. Try again.'; });
    }
  }

  double get _max => _from >= 0 ? (_batches[_from].left < _stock ? _batches[_from].left : _stock) : _stock;

  String? _problem() {
    final q = parseQty(_qty.text);
    if (q == null) return isKiloUnit(_unit) ? 'Enter the weight in kilos.' : 'Enter the quantity.';
    final p = qtyProblem(q, _unit);
    if (p != null) return p;
    if (q > _max + 1e-9) {
      return _from >= 0
          ? 'Only ${formatQty(_max, _unit)} is left from this delivery.'
          : 'Only ${formatQty(_stock, _unit)} is in stock.';
    }
    if (_from < 0 && _supplierId == null) return 'Choose the supplier to send it back to.';
    return null;
  }

  Future<void> _save() async {
    final problem = _problem();
    if (problem != null) {
      setState(() => _error = problem);
      return;
    }
    setState(() { _saving = true; _error = null; });
    try {
      await ApiService.postJson('/api/Products/${widget.product.id}/damaged', {
        'deliveryItemId': _from >= 0 ? _batches[_from].itemId : 0,
        'supplierId': _from >= 0 ? 0 : _supplierId,
        'qty': parseQty(_qty.text),
        'reason': _reason,
        'note': _note.text.trim(),
      });
      if (mounted) Navigator.pop(context, true);
    } on SessionExpiredException {
      if (mounted) handleSessionExpired(context);
    } on ApiException catch (e) {
      if (mounted) setState(() { _saving = false; _error = e.message; });
    } catch (_) {
      if (mounted) setState(() { _saving = false; _error = 'Could not save. Try again.'; });
    }
  }

  String _monthDay(DateTime d) => '${Brand.months[d.month - 1].substring(0, 3)} ${d.day}';

  @override
  Widget build(BuildContext context) {
    final p = widget.product;
    final kilo = isKiloUnit(_unit);
    return SingleChildScrollView(
      padding: EdgeInsets.fromLTRB(20, 4, 20, 20 + MediaQuery.of(context).viewInsets.bottom),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          const Text('Mark damaged or rusted',
              style: TextStyle(fontSize: 18, fontWeight: FontWeight.w800, color: Brand.ink)),
          const SizedBox(height: 2),
          Text('${p.name}${p.measurement.isEmpty ? '' : ' ${p.measurement}'}  ·  ${formatQty(_stock, _unit)} in stock',
              style: const TextStyle(color: Brand.muted)),
          const SizedBox(height: 14),
          if (_loading)
            const Padding(padding: EdgeInsets.all(24), child: Center(child: CircularProgressIndicator()))
          else ...[
            DropdownButtonFormField<int>(
              value: _from,
              isExpanded: true,
              decoration: const InputDecoration(labelText: 'Which delivery is it from?'),
              items: [
                for (var i = 0; i < _batches.length; i++)
                  DropdownMenuItem(
                    value: i,
                    child: Text(
                        '${_batches[i].batchNo} · ${formatQty(_batches[i].left, _unit)} left · '
                        '${_batches[i].company} (${_monthDay(_batches[i].date)})',
                        overflow: TextOverflow.ellipsis),
                  ),
                const DropdownMenuItem(value: -1, child: Text('Not from a listed delivery')),
              ],
              onChanged: _saving ? null : (v) => setState(() { _from = v ?? -1; _error = null; }),
            ),
            if (_from < 0) ...[
              const SizedBox(height: 12),
              DropdownButtonFormField<int>(
                value: _supplierId,
                isExpanded: true,
                decoration: const InputDecoration(labelText: 'Supplier to send it back to'),
                items: [
                  for (final s in _suppliers)
                    DropdownMenuItem(value: s.id, child: Text(s.label, overflow: TextOverflow.ellipsis)),
                ],
                onChanged: _saving ? null : (v) => setState(() { _supplierId = v; _error = null; }),
              ),
            ],
            const SizedBox(height: 14),
            SegmentedButton<String>(
              segments: const [
                ButtonSegment(value: 'damaged', label: Text('Damaged')),
                ButtonSegment(value: 'rusted', label: Text('Rusted')),
              ],
              selected: {_reason},
              onSelectionChanged: _saving ? null : (s) => setState(() => _reason = s.first),
            ),
            const SizedBox(height: 14),
            TextField(
              controller: _qty,
              enabled: !_saving,
              keyboardType: TextInputType.numberWithOptions(decimal: kilo),
              inputFormatters: [
                kilo
                    ? FilteringTextInputFormatter.allow(RegExp(r'^\d{0,6}(\.\d{0,3})?'))
                    : FilteringTextInputFormatter.digitsOnly,
                LengthLimitingTextInputFormatter(10),
              ],
              onChanged: (_) => setState(() => _error = null),
              decoration: InputDecoration(
                labelText: kilo ? 'Weight (kg)' : 'Quantity (pieces)',
                suffixIcon: TextButton(
                  onPressed: _saving ? null : () => setState(() => _qty.text = qtyNumber(_max).replaceAll(',', '')),
                  child: Text('All ${formatQty(_max, _unit)}'),
                ),
              ),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: _note,
              enabled: !_saving,
              maxLength: 255,
              decoration: const InputDecoration(labelText: 'Note (optional), e.g. rust on the threads'),
            ),
            const Text(
              'It leaves the stock now and cannot be sold. It stays out until the supplier replaces it '
              '(it comes back into stock) or refunds it. The refund request letter is made on the desktop, '
              'in Supplier Returns.',
              style: TextStyle(fontSize: 12, color: Brand.muted),
            ),
          ],
          if (_error != null) ...[
            const SizedBox(height: 10),
            Text(_error!, style: const TextStyle(color: Brand.alert, fontWeight: FontWeight.w600)),
          ],
          const SizedBox(height: 16),
          FilledButton(
            onPressed: _loading || _saving ? null : _save,
            style: FilledButton.styleFrom(minimumSize: const Size.fromHeight(50)),
            child: _saving
                ? const SizedBox(width: 22, height: 22, child: CircularProgressIndicator(strokeWidth: 2.4, color: Colors.white))
                : const Text('Take out of stock'),
          ),
        ],
      ),
    );
  }
}
