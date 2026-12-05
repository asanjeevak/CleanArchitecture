import AddBoxRoundedIcon from "@mui/icons-material/AddBoxRounded";
import Inventory2OutlinedIcon from "@mui/icons-material/Inventory2Outlined";
import {
  Alert,
  Box,
  Button,
  Card,
  CardContent,
  CircularProgress,
  Stack,
  TextField,
  Typography,
} from "@mui/material";
import { zodResolver } from "@hookform/resolvers/zod";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useMemo } from "react";
import { useForm } from "react-hook-form";
import { useAuth } from "react-oidc-context";
import { z } from "zod";
import { createApiClient, type Product } from "../api";
import { PageHeader } from "../components/PageHeader";
import { formatCurrency } from "../money";

const productSchema = z.object({
  sku: z.string().trim().min(1, "Enter a SKU.").max(64),
  name: z.string().trim().min(1, "Enter a product name.").max(160),
  unitPrice: z.number().min(0.01, "Price must be positive.").max(999999999.99),
  availableQuantity: z.number().int().min(0, "Stock cannot be negative."),
});

type ProductForm = z.infer<typeof productSchema>;

export function CatalogPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const token = auth.user?.access_token ?? "";
  const accountId = auth.user?.profile.sub ?? "current";
  const api = useMemo(() => createApiClient(token), [token]);
  const products = useQuery({
    queryKey: ["products", accountId],
    queryFn: () => api.get<Product[]>("/api/products"),
    enabled: Boolean(token),
  });
  const form = useForm<ProductForm>({
    resolver: zodResolver(productSchema),
    defaultValues: { sku: "", name: "", unitPrice: 0, availableQuantity: 0 },
  });
  const createProduct = useMutation({
    mutationFn: (request: ProductForm) => api.post<Product>("/api/products", request),
    onSuccess: async () => {
      form.reset({ sku: "", name: "", unitPrice: 0, availableQuantity: 0 });
      await queryClient.invalidateQueries({ queryKey: ["products", accountId] });
    },
  });

  return (
    <Box>
      <PageHeader
        eyebrow="The collection"
        title="Find your next favorite."
        description="A considered catalog of practical essentials, ready to move from shelf to checkout."
      />
      <Box sx={{ display: "grid", gap: 2.5, gridTemplateColumns: { xs: "1fr", md: "minmax(0, 1.4fr) minmax(280px, 0.6fr)" } }}>
        <Stack spacing={2}>
          {products.isPending && <CircularProgress aria-label="Loading products" size={28} />}
          {products.isError && <Alert severity="error">{products.error.message}</Alert>}
          {products.data?.length === 0 && <Alert severity="info">The catalog is empty. Add a product to prepare your first order.</Alert>}
          <Box sx={{ display: "grid", gap: 2, gridTemplateColumns: { xs: "1fr", sm: "repeat(2, minmax(0, 1fr))" } }}>
            {products.data?.map((product, index) => (
              <Card key={product.id} sx={{ overflow: "hidden" }}>
                <Box className={`product-art product-art-${index % 4}`}>
                  <Inventory2OutlinedIcon sx={{ fontSize: 44, opacity: 0.82 }} />
                  <Typography className="product-sku" variant="overline">{product.sku}</Typography>
                </Box>
                <CardContent>
                  <Stack spacing={1}>
                    <Typography component="h2" fontWeight={700} variant="h6">{product.name}</Typography>
                    <Stack alignItems="center" direction="row" justifyContent="space-between">
                      <Typography color="primary.dark" fontWeight={750} variant="h6">{formatCurrency(product.unitPrice)}</Typography>
                      <Typography color="text.secondary" variant="body2">
                        {product.availableQuantity > 0 ? `${product.availableQuantity} available` : "Out of stock"}
                      </Typography>
                    </Stack>
                  </Stack>
                </CardContent>
              </Card>
            ))}
          </Box>
        </Stack>

        <Card>
          <CardContent sx={{ p: { xs: 2.5, sm: 3 } }}>
            <Stack spacing={2.25}>
              <Box>
                <Typography variant="h6" fontWeight={700}>Add to catalog</Typography>
                <Typography color="text.secondary" variant="body2">The SKU is unique; price and stock are protected by database constraints.</Typography>
              </Box>
              <Box component="form" noValidate onSubmit={form.handleSubmit((value) => createProduct.mutate(value))}>
                <Stack spacing={2}>
                  <TextField error={Boolean(form.formState.errors.sku)} fullWidth helperText={form.formState.errors.sku?.message} label="SKU" {...form.register("sku")} />
                  <TextField error={Boolean(form.formState.errors.name)} fullWidth helperText={form.formState.errors.name?.message} label="Product name" {...form.register("name")} />
                  <TextField
                    error={Boolean(form.formState.errors.unitPrice)}
                    fullWidth
                    helperText={form.formState.errors.unitPrice?.message}
                    inputProps={{ min: 0.01, step: 0.01 }}
                    label="Unit price"
                    type="number"
                    {...form.register("unitPrice", { valueAsNumber: true })}
                  />
                  <TextField
                    error={Boolean(form.formState.errors.availableQuantity)}
                    fullWidth
                    helperText={form.formState.errors.availableQuantity?.message}
                    inputProps={{ min: 0, step: 1 }}
                    label="Starting stock"
                    type="number"
                    {...form.register("availableQuantity", { valueAsNumber: true })}
                  />
                  {createProduct.isError && <Alert severity="error">{createProduct.error.message}</Alert>}
                  <Button disabled={createProduct.isPending} startIcon={<AddBoxRoundedIcon />} type="submit" variant="contained">
                    {createProduct.isPending ? "Saving…" : "Add product"}
                  </Button>
                </Stack>
              </Box>
            </Stack>
          </CardContent>
        </Card>
      </Box>
    </Box>
  );
}