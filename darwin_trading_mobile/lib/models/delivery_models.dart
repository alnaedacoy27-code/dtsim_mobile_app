import '../services/units.dart';

double _d(dynamic v) => (v as num?)?.toDouble() ?? 0;
int _i(dynamic v) => (v as num?)?.toInt() ?? 0;
String _s(dynamic v) => (v ?? '').toString();
DateTime _dt(dynamic v) =>
    DateTime.tryParse(_s(v)) ?? DateTime.fromMillisecondsSinceEpoch(0);

String fmtDate(DateTime d) {
  String two(int n) => n.toString().padLeft(2, '0');
  return '${d.year}-${two(d.month)}-${two(d.day)}';
}

class Supplier {
  final int id;
  final String companyName;
  final String companyAddress;
  final String name;

  const Supplier(this.id, this.companyName, this.companyAddress, this.name);

  factory Supplier.fromJson(Map<String, dynamic> j) => Supplier(
        _i(j['id']),
        _s(j['companyName']),
        _s(j['companyAddress']),
        _s(j['name']),
      );

  String get label =>
      companyAddress.isEmpty ? companyName : '$companyName · $companyAddress';
}

class DeliveryBatch {
  final int id;
  final String batchNo;
  final String status; // draft | checking (from a purchase order, not sent yet) | sent
  final DateTime deliveryDate;
  final double totalCost;
  final double expectedProfit;
  final String companyName;
  final String companyAddress;
  final String contact;
  final int itemCount;
  final String poNo; // '' when not made from a purchase order

  const DeliveryBatch({
    required this.id,
    required this.batchNo,
    required this.status,
    required this.deliveryDate,
    required this.totalCost,
    required this.expectedProfit,
    required this.companyName,
    required this.companyAddress,
    required this.contact,
    required this.itemCount,
    this.poNo = '',
  });

  /// Not sent to inventory yet (a draft, or a delivery from an order being checked).
  bool get isDraft => status == 'draft' || status == 'checking';
  bool get isChecking => status == 'checking';

  factory DeliveryBatch.fromJson(Map<String, dynamic> j) => DeliveryBatch(
        id: _i(j['id']),
        batchNo: _s(j['batchNo']),
        status: _s(j['status']),
        deliveryDate: _dt(j['deliveryDate']),
        totalCost: _d(j['totalCost']),
        expectedProfit: _d(j['expectedProfit']),
        companyName: _s(j['companyName']),
        companyAddress: _s(j['companyAddress']),
        contact: _s(j['contact']),
        itemCount: _i(j['itemCount']),
        poNo: _s(j['poNo']),
      );
}

class DeliveryItem {
  final int id;
  final int productId;
  final String name;
  final String measurement;
  final String barcode;
  final String category;
  final double qty; // always in pieces, or kilos for an item sold per kilo
  final double costPrice; // per piece / per kg
  final String costMode; // piece | pack | kilo (an item sold per piece, bought by weight)
  final double packSize; // pieces (or kilos) in one pack
  final double enteredCost; // per piece / kg / pack; the price of one kilo when bought by weight
  final double sellingPrice;
  final double lineCost;
  final double expectedProfit;

  const DeliveryItem({
    required this.id,
    required this.productId,
    required this.name,
    required this.measurement,
    required this.barcode,
    required this.category,
    required this.qty,
    required this.costPrice,
    required this.costMode,
    required this.packSize,
    required this.enteredCost,
    required this.sellingPrice,
    required this.lineCost,
    required this.expectedProfit,
    this.unit = unitPiece,
    this.qtyOver = 0,
    this.qtyDamaged = 0,
    this.qtyWrong = 0,
    this.weightKg,
    this.boxSize,
  });

  /// 'piece' or 'kilo'.
  final String unit;

  final double qtyOver;
  final double qtyDamaged;
  final double qtyWrong;

  /// Bought by weight: the total kilos on the supplier's receipt (null for every other line).
  final double? weightKg;

  /// Pieces in one box when the item is sold by the box (a pack starts at this size).
  final double? boxSize;

  /// What arrived minus what goes back to the supplier.
  double get good => qty - qtyOver - qtyDamaged - qtyWrong;
  bool get isKilo => isKiloUnit(unit);

  bool get byPack => costMode == 'pack';
  bool get byWeight => costMode == 'kilo' && weightKg != null;

  /// What the user typed as the quantity (whole packs when costing by pack).
  double get enteredQty => byPack && packSize > 0 ? (qty / packSize).roundToDouble() : qty;

  String get title => measurement.isEmpty ? name : '$name · $measurement';

  factory DeliveryItem.fromJson(Map<String, dynamic> j) => DeliveryItem(
        id: _i(j['id']),
        productId: _i(j['productId']),
        name: _s(j['name']),
        measurement: _s(j['measurement']),
        barcode: _s(j['barcode']),
        category: _s(j['category']),
        qty: _d(j['qty']),
        costPrice: _d(j['costPrice']),
        costMode: _s(j['costMode']),
        packSize: _d(j['packSize']),
        unit: normalizeUnit(j['unit']),
        enteredCost: _d(j['enteredCost']),
        sellingPrice: _d(j['sellingPrice']),
        lineCost: _d(j['lineCost']),
        expectedProfit: _d(j['expectedProfit']),
        qtyOver: _d(j['qtyOver']),
        qtyDamaged: _d(j['qtyDamaged']),
        qtyWrong: _d(j['qtyWrong']),
        weightKg: (j['weightKg'] as num?)?.toDouble(),
        boxSize: (j['boxSize'] as num?)?.toDouble(),
      );
}

class BatchDetail {
  final int id;
  final String batchNo;
  final String status;
  final DateTime deliveryDate;
  final int supplierId;
  final double totalCost;
  final double expectedProfit;
  final DateTime? sentAt;
  final String companyName;
  final String companyAddress;
  final String contact;
  final String? createdBy;
  final String? sentBy;
  final List<DeliveryItem> items;

  const BatchDetail({
    required this.id,
    required this.batchNo,
    required this.status,
    required this.deliveryDate,
    required this.supplierId,
    required this.totalCost,
    required this.expectedProfit,
    required this.sentAt,
    required this.companyName,
    required this.companyAddress,
    required this.contact,
    required this.createdBy,
    required this.sentBy,
    required this.items,
    this.purchaseOrderId = 0,
    this.poNo = '',
  });

  final int purchaseOrderId; // 0 when not made from a purchase order
  final String poNo;

  /// Not sent to inventory yet (a draft, or a delivery from an order being checked).
  bool get isDraft => status == 'draft' || status == 'checking';
  bool get isChecking => status == 'checking';

  factory BatchDetail.fromJson(Map<String, dynamic> j) => BatchDetail(
        id: _i(j['id']),
        batchNo: _s(j['batchNo']),
        status: _s(j['status']),
        deliveryDate: _dt(j['deliveryDate']),
        supplierId: _i(j['supplierId']),
        totalCost: _d(j['totalCost']),
        expectedProfit: _d(j['expectedProfit']),
        sentAt: j['sentAt'] == null ? null : _dt(j['sentAt']),
        companyName: _s(j['companyName']),
        companyAddress: _s(j['companyAddress']),
        contact: _s(j['contact']),
        createdBy: j['createdBy'] as String?,
        sentBy: j['sentBy'] as String?,
        items: ((j['items'] as List?) ?? [])
            .map((e) => DeliveryItem.fromJson((e as Map).cast<String, dynamic>()))
            .toList(),
        purchaseOrderId: _i(j['purchaseOrderId']),
        poNo: _s(j['poNo']),
      );
}

/// A purchase order sent to its supplier (on the desktop) that still has items to come.
class OrderToReceive {
  final int id;
  final String poNo;
  final DateTime orderDate;
  final DateTime? expectedDate;
  final double totalCost;
  final String companyName;
  final String companyAddress;
  final int itemCount;
  final int owedCount; // lines still owed
  final bool gotAny; // something already arrived (partly received)
  final String? checkingBatch; // a delivery from it already being checked

  const OrderToReceive({
    required this.id,
    required this.poNo,
    required this.orderDate,
    required this.expectedDate,
    required this.totalCost,
    required this.companyName,
    required this.companyAddress,
    required this.itemCount,
    required this.owedCount,
    required this.gotAny,
    required this.checkingBatch,
  });

  factory OrderToReceive.fromJson(Map<String, dynamic> j) => OrderToReceive(
        id: _i(j['id']),
        poNo: _s(j['poNo']),
        orderDate: _dt(j['orderDate']),
        expectedDate: j['expectedDate'] == null ? null : _dt(j['expectedDate']),
        totalCost: _d(j['totalCost']),
        companyName: _s(j['companyName']),
        companyAddress: _s(j['companyAddress']),
        itemCount: _i(j['itemCount']),
        owedCount: _i(j['owedCount']),
        gotAny: j['gotAny'] == true,
        checkingBatch: j['checkingBatch'] as String?,
      );
}

/// "2 pcs over, goes back, 1 pc damaged, goes back": what goes back to the supplier for one line ('' when none does).
String checkNote(DeliveryItem i) {
  final parts = <String>[];
  if (i.qtyOver > 0) parts.add('${formatQty(i.qtyOver, i.unit)} over, goes back');
  if (i.qtyDamaged > 0) parts.add('${formatQty(i.qtyDamaged, i.unit)} damaged, goes back');
  if (i.qtyWrong > 0) parts.add('${formatQty(i.qtyWrong, i.unit)} wrong item, goes back');
  return parts.join(', ');
}

/// What this supplier charged last time for a line of the same kind: by weight ('kilo'), or per piece / pack.
class LastPrice {
  final double costPrice; // per piece
  final String costMode; // piece | pack | kilo
  final double packSize;
  final double enteredCost; // the price of one kilo when bought by weight
  final double sellingPrice;
  final String batchNo;
  final double? weightKg; // bought by weight: the total kilos that time

  const LastPrice(this.costPrice, this.costMode, this.packSize,
      this.enteredCost, this.sellingPrice, this.batchNo, [this.weightKg]);

  /// What the price lock compares: the price per kilo when bought by weight, otherwise the cost per piece.
  double get lockValue => priceLockValue(costMode, costPrice, enteredCost);

  factory LastPrice.fromJson(Map<String, dynamic> j) => LastPrice(
        _d(j['costPrice']),
        _s(j['costMode']),
        _d(j['packSize']),
        _d(j['enteredCost']),
        _d(j['sellingPrice']),
        _s(j['batchNo']),
        (j['weightKg'] as num?)?.toDouble(),
      );
}