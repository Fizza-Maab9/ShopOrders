using System.Text.Json;

namespace ShopOrders.Client;

public sealed record Order(string Id, string Customer, string Item, int Qty, int Total, string Status, string Date = "");

public sealed class ShopForm : Form
{
    private readonly Dictionary<string, int> _menu = new()
    {
        ["Burger"] = 350, ["Pizza"] = 900, ["Fries"] = 200, ["Cold Drink"] = 100
    };

    private readonly OrderClient _client = new();
    private readonly TextBox _url = new() { Text = "ws://localhost:5000/ws", Width = 220 };
    private readonly Button _connect = new() { Text = "Connect", AutoSize = true };
    private readonly TextBox _customer = new() { PlaceholderText = "Customer name", Width = 150 };
    private readonly ComboBox _item = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly NumericUpDown _qty = new() { Minimum = 1, Maximum = 50, Width = 60 };
    private readonly Button _order = new() { Text = "Place Order", AutoSize = true, Enabled = false };
    private readonly Button _deliver = new() { Text = "Mark Delivered", AutoSize = true, Enabled = false };
    private readonly Button _cancel = new() { Text = "Cancel Order", AutoSize = true, Enabled = false };
    private readonly Button _bill = new() { Text = "Show Bill", AutoSize = true };
    private readonly Label _sale = new()
    {
        Text = "Total Sale: Rs 0", Dock = DockStyle.Bottom, Height = 36, TextAlign = ContentAlignment.MiddleRight,
        Font = new Font("Segoe UI", 14, FontStyle.Bold), ForeColor = Color.DarkGreen
    };
    private readonly Button _history = new() { Text = "Order History", AutoSize = true };
    private readonly Dictionary<string, int> _cart = new();
    private readonly Button _add = new() { Text = "Add Item", AutoSize = true };
    private readonly Button _clear = new() { Text = "Clear Items", AutoSize = true };
    private readonly Label _cartText = new() { Text = "Items: none", AutoSize = true, Margin = new Padding(6) };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
    };
    private readonly ToolStripStatusLabel _status = new("Disconnected");
    private Task? _session;

    public ShopForm()
    {
        Text = "My Shop - Live Orders";
        ClientSize = new Size(760, 500);
        BackColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 10);

        foreach (var name in _menu.Keys) _item.Items.Add(name);
        _item.SelectedIndex = 0;
        foreach (var column in new[] { "Customer", "Items", "Qty", "Total (Rs)", "Status" })
            _grid.Columns.Add(column, column);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        top.Controls.AddRange(new Control[] { _url, _connect });
        top.SetFlowBreak(_connect, true);
        top.Controls.AddRange(new Control[] { _customer, _item, _qty, _add });
        top.SetFlowBreak(_add, true);
        top.Controls.AddRange(new Control[] { _cartText, _clear });
        top.SetFlowBreak(_clear, true);
        top.Controls.AddRange(new Control[] { _order, _deliver, _cancel, _bill, _history });
        var title = new Label
        {
            Text = "MY SHOP - COUNTER", Dock = DockStyle.Top, Height = 48, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 18, FontStyle.Bold), BackColor = Color.SteelBlue, ForeColor = Color.White
        };
        var strip = new StatusStrip();
        strip.Items.Add(_status);
        Controls.AddRange(new Control[] { _grid, top, title, _sale, strip });

        _client.MessageReceived += Receive;
        _client.StatusChanged += status =>
        {
            if (IsDisposed) return;
            _status.Text = status;
            _order.Enabled = _deliver.Enabled = _cancel.Enabled = _client.IsConnected;
        };
        _connect.Click += async (_, _) => await ToggleAsync();
        _add.Click += (_, _) =>
        {
            var name = (string)_item.SelectedItem!;
            _cart[name] = _cart.GetValueOrDefault(name) + (int)_qty.Value;
            _qty.Value = 1;
            ShowCart();
        };
        _clear.Click += (_, _) => { _cart.Clear(); ShowCart(); };
        _order.Click += async (_, _) => await PlaceOrderAsync();
        _deliver.Click += async (_, _) => await ChangeStatusAsync("Delivered");
        _cancel.Click += async (_, _) => await ChangeStatusAsync("Cancelled");
        _bill.Click += (_, _) => ShowBill();
        _history.Click += (_, _) => ShowHistory();
        FormClosing += async (_, _) => await _client.DisconnectAsync();
    }

    private async Task ToggleAsync()
    {
        if (_session is { IsCompleted: false })
        {
            _connect.Enabled = false;
            await _client.DisconnectAsync();
            await _session;
            _connect.Text = "Connect";
            _connect.Enabled = _url.Enabled = true;
            return;
        }
        if (!Uri.TryCreate(_url.Text, UriKind.Absolute, out var uri) || uri.Scheme is not ("ws" or "wss"))
        {
            MessageBox.Show(this, "Enter a ws:// or wss:// address.");
            return;
        }
        _connect.Text = "Disconnect";
        _url.Enabled = false;
        _session = _client.RunAsync(uri);
    }

    private async Task PlaceOrderAsync()
    {
        var customer = _customer.Text.Trim();
        if (customer.Length == 0)
        {
            MessageBox.Show(this, "Enter the customer name.");
            return;
        }
        if (_cart.Count == 0)
        {
            MessageBox.Show(this, "Press Add Item first.");
            return;
        }
        var items = string.Join(", ", _cart.Select(c => $"{c.Key} x{c.Value} = Rs {c.Value * _menu[c.Key]}"));
        var qty = _cart.Values.Sum();
        var total = _cart.Sum(c => c.Value * _menu[c.Key]);
        try
        {
            await _client.SendAsync(JsonSerializer.Serialize(
                new Order(Guid.NewGuid().ToString(), customer, items, qty, total, "Pending",
                    DateTime.Now.ToString("dd-MM-yyyy hh:mm tt"))));
        }
        catch (Exception ex)
        {
            _status.Text = "Send failed: " + ex.Message;
            return;
        }
        _customer.Clear();
        _cart.Clear();
        ShowCart();
    }

    private void ShowCart() =>
        _cartText.Text = _cart.Count == 0
            ? "Items: none"
            : "Items: " + string.Join(", ", _cart.Select(c => $"{c.Key} x{c.Value}"));

    private async Task ChangeStatusAsync(string status)
    {
        // Only a pending order can be delivered or cancelled.
        if (_grid.CurrentRow?.Tag is Order { Status: "Pending" } order)
            await PublishAsync(order with { Status = status });
        else
            MessageBox.Show(this, "Select a pending order.");
    }

    private void ShowBill()
    {
        if (_grid.CurrentRow?.Tag is not Order order || order.Status == "Cancelled")
        {
            MessageBox.Show(this, "Select an order that is not cancelled.");
            return;
        }
        var bill = $"MY SHOP\n\nCustomer: {order.Customer}\n----------------\n" +
                   $"{order.Item.Replace(", ", "\n")}\n----------------\n" +
                   $"Total: Rs {order.Total}\n\nThank you!";

        if (MessageBox.Show(this, bill + "\n\nPrint bill?", "My Shop - Bill",
                MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        using var document = new System.Drawing.Printing.PrintDocument();
        document.PrintPage += (_, e) =>
            e.Graphics!.DrawString(bill, new Font("Consolas", 12), Brushes.Black, 50, 50);
        using var dialog = new PrintDialog { Document = document, UseEXDialog = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        try { document.Print(); }
        catch (Exception ex) { MessageBox.Show(this, "Print failed: " + ex.Message); }
    }

    private void ShowHistory()
    {
        using var window = new Form
        {
            Text = "Order History", ClientSize = new Size(850, 420), StartPosition = FormStartPosition.CenterParent
        };
        var table = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        foreach (var column in new[] { "Date", "Customer", "Items", "Total (Rs)", "Status" })
            table.Columns.Add(column, column);
        table.Columns[2].FillWeight = 250;
        table.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;

        foreach (DataGridViewRow row in _grid.Rows)
            if (row.Tag is Order order)
                table.Rows.Add(order.Date, order.Customer, order.Item, order.Total, order.Status);

        var count = new Label
        {
            Text = $"Total Orders: {table.Rows.Count}", Dock = DockStyle.Bottom, Height = 30,
            TextAlign = ContentAlignment.MiddleRight
        };
        window.Controls.AddRange(new Control[] { table, count });
        window.ShowDialog(this);
    }

    private async Task PublishAsync(Order order)
    {
        try { await _client.SendAsync(JsonSerializer.Serialize(order)); }
        catch (Exception ex) { _status.Text = "Send failed: " + ex.Message; }
    }

    private void Receive(string json)
    {
        if (IsDisposed) return;
        Order? order;
        try { order = JsonSerializer.Deserialize<Order>(json); }
        catch (JsonException) { return; }
        if (order?.Id is null) return;

        var row = _grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => ((Order)r.Tag!).Id == order.Id)
                  ?? _grid.Rows[_grid.Rows.Add()];
        row.Tag = order;
        row.SetValues(order.Customer, order.Item, order.Qty, order.Total, order.Status);
        row.DefaultCellStyle.BackColor = order.Status switch
        {
            "Delivered" => Color.LightGreen,
            "Cancelled" => Color.LightCoral,
            _ => Color.White
        };
        var total = _grid.Rows.Cast<DataGridViewRow>()
            .Select(r => r.Tag as Order)
            .Where(o => o?.Status == "Delivered")
            .Sum(o => o!.Total);
        _sale.Text = $"Total Sale: Rs {total}";
    }
}