import 'package:darwin_trading_mobile/models/delivery_models.dart';
import 'package:flutter_test/flutter_test.dart';

DeliveryItem _line({double qty = 10, double owed = 10, double cost = 5, bool onOrder = true}) => DeliveryItem(
      id: 1,
      productId: 1,
      name: 'Soap',
      measurement: '',
      barcode: '',
      category: '',
      qty: qty,
      costPrice: cost,
      costMode: 'piece',
      packSize: 1,
      enteredCost: cost,
      sellingPrice: 8,
      lineCost: qty * cost,
      expectedProfit: 0,
      onOrder: onOrder,
      ordered: 10,
      orderedCost: 5,
      orderedEntered: 5,
      owedBefore: owed,
    );

void main() {
  test('everything as ordered', () {
    expect(checkNote(_line()), 'Matches the order');
  });
  test('damaged items go back and stay owed', () {
    expect(checkNote(_line(), damaged: 2), '2 pcs damaged, goes back, 2 pcs still owed');
  });
  test('more than owed', () {
    expect(checkNote(_line(qty: 12)), '2 pcs more than owed');
  });
  test('a different cost', () {
    expect(checkNote(_line(cost: 5.5)), 'cost +₱0.50 per piece');
  });
  test('an item not on the order', () {
    expect(checkNote(_line(onOrder: false)), 'Not on the order');
  });
}
