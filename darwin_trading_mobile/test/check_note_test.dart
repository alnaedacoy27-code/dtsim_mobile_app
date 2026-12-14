import 'package:darwin_trading_mobile/models/delivery_models.dart';
import 'package:flutter_test/flutter_test.dart';

DeliveryItem _line({double over = 0, double damaged = 0, double wrong = 0}) => DeliveryItem(
      id: 1,
      productId: 1,
      name: 'Soap',
      measurement: '',
      barcode: '',
      category: '',
      qty: 10,
      costPrice: 5,
      costMode: 'piece',
      packSize: 1,
      enteredCost: 5,
      sellingPrice: 8,
      lineCost: 50,
      expectedProfit: 0,
      qtyOver: over,
      qtyDamaged: damaged,
      qtyWrong: wrong,
    );

void main() {
  test('nothing goes back: no note', () {
    expect(checkNote(_line()), '');
  });
  test('damaged items go back', () {
    expect(checkNote(_line(damaged: 2)), '2 pcs damaged, goes back');
  });
  test('over and wrong items go back, in that order', () {
    expect(checkNote(_line(over: 1, wrong: 1)), '1 pc over, goes back, 1 pc wrong item, goes back');
  });
}
