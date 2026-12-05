import AddShoppingCartRoundedIcon from "@mui/icons-material/AddShoppingCartRounded";
import CancelRoundedIcon from "@mui/icons-material/CancelRounded";
import DeleteOutlineRoundedIcon from "@mui/icons-material/DeleteOutlineRounded";
import LocalShippingOutlinedIcon from "@mui/icons-material/LocalShippingOutlined";
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  CircularProgress,
  Divider,
  MenuItem,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo, useState } from "react";
import { useAuth } from "react-oidc-context";
import { createApiClient, type Customer, type Order, type Product } from "../api";
import { PageHeader } from "../components/PageHeader";
import { calculateTotal, formatCurrency } from "../money";

interface CartLine {
  product: Product;
  quantity: number;
}

export function CheckoutPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const token = auth.user?.access_token ?? "";
  const accountId = auth.user?.profile.sub ?? "current";
  const api = useMemo(() => createApiClient(token), [token]);
  const [customerId, setCustomerId] = useState("");
  const [cart, setCart] = useState<CartLine[]>([]);
  const [quantities, setQuantities] = useState<Record<string, string>>({});
  const [cartError, setCartError] = useState("");
  const [placedOrder, setPlacedOrder] = useState<Order | null>(null);

  const customers = useQuery({
    queryKey: ["customers", accountId],
    queryFn: () => api.get<Customer[]>("/api/customers"),
    enabled: Boolean(token),
  });
  const products = useQuery({
    queryKey: ["products", accountId],
    queryFn: () => api.get<Product[]>("/api/products"),
    enabled: Boolean(token),
  });
  const placeOrder = useMutation({
    mutationFn: () => api.post<Order>("/api/orders", {
      customerId,
      items: cart.map((line) => ({ productId: line.product.id, quantity: line.quantity })),
    }),
    onSuccess: async (order) => {
      setPlacedOrder(order);
      setCart([]);
      setCartError("");
      await queryClient.invalidateQueries({ queryKey: ["products", accountId] });
    },
  });
  const cancelOrder = useMutation({
    mutationFn: (orderId: string) => api.post<void>(`/api/orders/${orderId}/cancel`),
    onSuccess: async (_, orderId) => {
      setPlacedOrder((current) => current?.id === orderId ? { ...current, status: "Cancelled" } : current);
      await queryClient.invalidateQueries({ queryKey: ["products", accountId] });
    },
  });
  const total = calculateTotal(cart.map((line) => ({ unitPrice: line.product.unitPrice, quantity: line.quantity })));

  function addToCart(product: Product) {
    const quantity = Number(quantities[product.id] ?? "1");
    if (!Number.isInteger(quantity) || quantity < 1 || quantity > 1000) {
      setCartError("Choose a quantity between 1 and 1,000.");
      return;
    }

    const currentQuantity = cart.find((line) => line.product.id === product.id)?.quantity ?? 0;
    if (currentQuantity + quantity > product.availableQuantity) {
      setCartError(`Only ${product.availableQuantity} ${product.name} available.`);
      return;
    }

    setCart((current) => {
      const existing = current.find((line) => line.product.id === product.id);
      return existing
        ? current.map((line) => line.product.id === product.id ? { ...line, quantity: line.quantity + quantity } : line)
        : [...current, { product, quantity }];
    });
    setCartError("");
  }

  function removeFromCart(productId: string) {
    setCart((current) => current.filter((line) => line.product.id !== productId));
  }

  return (
    <Box>
      <PageHeader
        eyebrow="A good choice"
        title="Make it yours."
        description="Choose a customer, build a small cart, and reserve every item in one atomic checkout."
      />
      <Box sx={{ display: "grid", gap: 2.5, gridTemplateColumns: { xs: "1fr", lg: "minmax(0, 1.4fr) minmax(320px, 0.6fr)" } }}>
        <Stack spacing={2.5}>
          <Card>
            <CardContent sx={{ p: { xs: 2.5, sm: 3 } }}>
              <Stack spacing={2}>
                <Box>
                  <Typography variant="h6" fontWeight={700}>Choose for someone</Typography>
                  <Typography color="text.secondary" variant="body2">The order is linked to this customer.</Typography>
                </Box>
                {customers.isPending && <CircularProgress aria-label="Loading customers" size={26} />}
                {customers.isError && <Alert severity="error">{customers.error.message}</Alert>}
                {customers.data?.length === 0 && <Alert severity="info">Add a customer before creating an order.</Alert>}
                <TextField
                  fullWidth
                  label="Customer"
                  onChange={(event) => setCustomerId(event.target.value)}
                  select
                  value={customerId}
                >
                  {customers.data?.map((customer) => (
                    <MenuItem key={customer.id} value={customer.id}>{customer.name} · {customer.email}</MenuItem>
                  ))}
                </TextField>
              </Stack>
            </CardContent>
          </Card>

          <Box>
            <Stack alignItems="baseline" direction="row" justifyContent="space-between" sx={{ mb: 1.5 }}>
              <Typography component="h2" variant="h5" fontWeight={700}>Add something useful</Typography>
              <Typography color="text.secondary" variant="body2">{products.data?.length ?? 0} items</Typography>
            </Stack>
            {products.isPending && <CircularProgress aria-label="Loading products" size={26} />}
            {products.isError && <Alert severity="error">{products.error.message}</Alert>}
            {products.data?.length === 0 && <Alert severity="info">Add a product to the catalog before checkout.</Alert>}
            <Box sx={{ display: "grid", gap: 1.5, gridTemplateColumns: { xs: "1fr", sm: "repeat(2, minmax(0, 1fr))" } }}>
              {products.data?.map((product) => (
                <Card key={product.id}>
                  <CardContent>
                    <Stack spacing={1.5}>
                      <Box>
                        <Typography fontWeight={700}>{product.name}</Typography>
                                          <Typography color="text.secondary" variant="body2">{product.sku} · {formatCurrency(product.unitPrice)}</Typography>
                      </Box>
                      <Stack alignItems="center" direction="row" spacing={1}>
                        <TextField
                          disabled={product.availableQuantity === 0}
                          inputProps={{ min: 1, max: product.availableQuantity, step: 1 }}
                          label="Qty"
                          onChange={(event) => setQuantities((current) => ({ ...current, [product.id]: event.target.value }))}
                          size="small"
                          sx={{ width: 100 }}
                          type="number"
                          value={quantities[product.id] ?? "1"}
                        />
                        <Button
                          aria-label={`Add ${product.name} to cart`}
                          disabled={product.availableQuantity === 0}
                          onClick={() => addToCart(product)}
                          startIcon={<AddShoppingCartRoundedIcon />}
                          variant="outlined"
                        >
                          Add
                        </Button>
                      </Stack>
                      <Typography color={product.availableQuantity > 0 ? "text.secondary" : "error"} variant="caption">
                        {product.availableQuantity > 0 ? `${product.availableQuantity} in stock` : "Currently unavailable"}
                      </Typography>
                    </Stack>
                  </CardContent>
                </Card>
              ))}
            </Box>
          </Box>
        </Stack>

        <Stack spacing={2.5}>
          <Card>
            <CardContent sx={{ p: { xs: 2.5, sm: 3 } }}>
              <Stack spacing={2}>
                <Stack alignItems="center" direction="row" justifyContent="space-between">
                  <Typography variant="h6" fontWeight={700}>Your order</Typography>
                  <LocalShippingOutlinedIcon color="action" />
                </Stack>
                {cart.length === 0 && <Typography color="text.secondary">Your cart is waiting for its first item.</Typography>}
                {cart.map((line) => (
                  <Stack alignItems="center" direction="row" key={line.product.id} justifyContent="space-between" spacing={1}>
                    <Box minWidth={0}>
                      <Typography fontWeight={650} noWrap>{line.product.name}</Typography>
                      <Typography color="text.secondary" variant="body2">{line.quantity} × {formatCurrency(line.product.unitPrice)}</Typography>
                    </Box>
                    <Stack alignItems="center" direction="row" spacing={0.5}>
                      <Typography fontWeight={650}>{formatCurrency(line.product.unitPrice * line.quantity)}</Typography>
                      <Button aria-label={`Remove ${line.product.name}`} color="inherit" onClick={() => removeFromCart(line.product.id)} size="small">
                        <DeleteOutlineRoundedIcon fontSize="small" />
                      </Button>
                    </Stack>
                  </Stack>
                ))}
                <Divider />
                <Stack alignItems="center" direction="row" justifyContent="space-between">
                  <Typography color="text.secondary">Subtotal</Typography>
                  <Typography fontWeight={750} variant="h6">{formatCurrency(total)}</Typography>
                </Stack>
                <Typography color="text.secondary" variant="caption">Prices are snapshots at checkout. Taxes and shipping are outside this sample.</Typography>
                {cartError && <Alert onClose={() => setCartError("")} severity="warning">{cartError}</Alert>}
                {placeOrder.isError && <Alert severity="error">{placeOrder.error.message}</Alert>}
                <Button
                  disabled={!customerId || cart.length === 0 || placeOrder.isPending}
                  onClick={() => placeOrder.mutate()}
                  size="large"
                  variant="contained"
                >
                  {placeOrder.isPending ? "Placing order…" : "Place order"}
                </Button>
              </Stack>
            </CardContent>
          </Card>

          {placedOrder && (
            <Card className="order-confirmation">
              <CardContent>
                <Stack spacing={1.5}>
                  <Typography color="success.dark" fontWeight={750} variant="overline">Order confirmed</Typography>
                  <Typography fontWeight={700} variant="h6">{formatCurrency(placedOrder.total)}</Typography>
                  <Typography color="text.secondary" variant="body2">Reference {placedOrder.id.slice(0, 8).toUpperCase()} · {placedOrder.status}</Typography>
                  {placedOrder.status === "Placed" && (
                    <Button
                      color="inherit"
                      disabled={cancelOrder.isPending}
                      onClick={() => cancelOrder.mutate(placedOrder.id)}
                      startIcon={<CancelRoundedIcon />}
                      variant="outlined"
                    >
                      Cancel order
                    </Button>
                  )}
                  {cancelOrder.isError && <Alert severity="error">{cancelOrder.error.message}</Alert>}
                </Stack>
              </CardContent>
            </Card>
          )}
        </Stack>
      </Box>
    </Box>
  );
}