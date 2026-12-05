import PersonAddRoundedIcon from "@mui/icons-material/PersonAddRounded";
import {
  Alert,
  Avatar,
  Box,
  Button,
  Card,
  CardContent,
  CircularProgress,
  Divider,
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
import { createApiClient, type Customer } from "../api";
import { PageHeader } from "../components/PageHeader";

const customerSchema = z.object({
  name: z.string().trim().min(1, "Enter a customer name.").max(120),
  email: z.email("Enter a valid email address.").max(254),
  phone: z.string().trim().min(1, "Enter a phone number.").max(32),
});

type CustomerForm = z.infer<typeof customerSchema>;

export function CustomersPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const token = auth.user?.access_token ?? "";
  const accountId = auth.user?.profile.sub ?? "current";
  const api = useMemo(() => createApiClient(token), [token]);
  const customers = useQuery({
    queryKey: ["customers", accountId],
    queryFn: () => api.get<Customer[]>("/api/customers"),
    enabled: Boolean(token),
  });
  const form = useForm<CustomerForm>({
    resolver: zodResolver(customerSchema),
    defaultValues: { name: "", email: "", phone: "" },
  });
  const createCustomer = useMutation({
    mutationFn: (request: CustomerForm) => api.post<Customer>("/api/customers", request),
    onSuccess: async () => {
      form.reset();
      await queryClient.invalidateQueries({ queryKey: ["customers", accountId] });
    },
  });

  return (
    <Box>
      <PageHeader
        eyebrow="Relationships"
        title="Customers"
        description="Keep customer contact details together so every order starts with the right person."
      />
      <Box sx={{ display: "grid", gap: 2.5, gridTemplateColumns: { xs: "1fr", md: "minmax(280px, 0.8fr) minmax(0, 1.2fr)" } }}>
        <Card>
          <CardContent sx={{ p: { xs: 2.5, sm: 3 } }}>
            <Stack spacing={2.25}>
              <Box>
                <Typography variant="h6" fontWeight={700}>Add a customer</Typography>
                <Typography color="text.secondary" variant="body2">Contact details are validated before they reach the API.</Typography>
              </Box>
              <Box component="form" noValidate onSubmit={form.handleSubmit((value) => createCustomer.mutate(value))}>
                <Stack spacing={2}>
                  <TextField
                    autoComplete="name"
                    error={Boolean(form.formState.errors.name)}
                    fullWidth
                    helperText={form.formState.errors.name?.message}
                    label="Full name"
                    {...form.register("name")}
                  />
                  <TextField
                    autoComplete="email"
                    error={Boolean(form.formState.errors.email)}
                    fullWidth
                    helperText={form.formState.errors.email?.message}
                    label="Email address"
                    type="email"
                    {...form.register("email")}
                  />
                  <TextField
                    autoComplete="tel"
                    error={Boolean(form.formState.errors.phone)}
                    fullWidth
                    helperText={form.formState.errors.phone?.message}
                    label="Phone"
                    {...form.register("phone")}
                  />
                  {createCustomer.isError && <Alert severity="error">{createCustomer.error.message}</Alert>}
                  <Button disabled={createCustomer.isPending} startIcon={<PersonAddRoundedIcon />} type="submit" variant="contained">
                    {createCustomer.isPending ? "Saving…" : "Save customer"}
                  </Button>
                </Stack>
              </Box>
            </Stack>
          </CardContent>
        </Card>

        <Card>
          <CardContent sx={{ p: { xs: 2.5, sm: 3 } }}>
            <Stack spacing={2}>
              <Box>
                <Typography variant="h6" fontWeight={700}>Customer directory</Typography>
                <Typography color="text.secondary" variant="body2">{customers.data?.length ?? 0} saved contacts</Typography>
              </Box>
              {customers.isPending && <CircularProgress aria-label="Loading customers" size={28} />}
              {customers.isError && <Alert severity="error">{customers.error.message}</Alert>}
              {customers.data?.length === 0 && <Alert severity="info">No customers yet. Add the first contact to get started.</Alert>}
              {customers.data?.map((customer, index) => (
                <Box key={customer.id}>
                  {index > 0 && <Divider sx={{ mb: 2 }} />}
                  <Stack alignItems="center" direction="row" spacing={1.5}>
                    <Avatar sx={{ bgcolor: "primary.light", color: "primary.dark", fontWeight: 700 }}>
                      {customer.name.trim().charAt(0).toUpperCase()}
                    </Avatar>
                    <Box minWidth={0}>
                      <Typography fontWeight={650} noWrap>{customer.name}</Typography>
                      <Typography color="text.secondary" noWrap variant="body2">{customer.email} · {customer.phone}</Typography>
                    </Box>
                  </Stack>
                </Box>
              ))}
            </Stack>
          </CardContent>
        </Card>
      </Box>
    </Box>
  );
}