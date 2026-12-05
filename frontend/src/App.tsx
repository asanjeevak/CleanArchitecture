import Inventory2OutlinedIcon from "@mui/icons-material/Inventory2Outlined";
import LogoutRoundedIcon from "@mui/icons-material/LogoutRounded";
import PeopleAltOutlinedIcon from "@mui/icons-material/PeopleAltOutlined";
import ShoppingBagOutlinedIcon from "@mui/icons-material/ShoppingBagOutlined";
import StorefrontRoundedIcon from "@mui/icons-material/StorefrontRounded";
import {
  AppBar,
  Avatar,
  Box,
  Button,
  CircularProgress,
  Container,
  IconButton,
  Stack,
  Toolbar,
  Tooltip,
  Typography,
} from "@mui/material";
import { CssBaseline, ThemeProvider, createTheme } from "@mui/material";
import { useQueryClient } from "@tanstack/react-query";
import { Navigate, NavLink, Route, Routes, useLocation } from "react-router-dom";
import { useAuth } from "react-oidc-context";
import { lazy, Suspense } from "react";

const CatalogPage = lazy(() => import("./pages/CatalogPage").then((module) => ({ default: module.CatalogPage })));
const CheckoutPage = lazy(() => import("./pages/CheckoutPage").then((module) => ({ default: module.CheckoutPage })));
const CustomersPage = lazy(() => import("./pages/CustomersPage").then((module) => ({ default: module.CustomersPage })));

const navigation = [
  { path: "/catalog", label: "Catalog", icon: <Inventory2OutlinedIcon fontSize="small" /> },
  { path: "/customers", label: "Customers", icon: <PeopleAltOutlinedIcon fontSize="small" /> },
  { path: "/checkout", label: "Checkout", icon: <ShoppingBagOutlinedIcon fontSize="small" /> },
];

const theme = createTheme({
  palette: {
    mode: "light",
    primary: { main: "#203a57", dark: "#14283d", light: "#e4edf5" },
    secondary: { main: "#d17b49" },
    background: { default: "#f4f6f7", paper: "#ffffff" },
    success: { main: "#277356" },
  },
  shape: { borderRadius: 16 },
  typography: {
    fontFamily: 'Inter, ui-sans-serif, system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif',
    button: { textTransform: "none", fontWeight: 650 },
  },
  components: {
    MuiCard: { styleOverrides: { root: { border: "1px solid #e6eaed", boxShadow: "0 12px 32px rgba(20, 40, 61, 0.045)" } } },
    MuiButton: { styleOverrides: { root: { borderRadius: 12, paddingInline: 18 } } },
  },
});

export function App() {
  return (
    <ThemeProvider theme={theme}>
      <CssBaseline />
      <Storefront />
    </ThemeProvider>
  );
}

function Storefront() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const location = useLocation();

  const displayName = String(
    auth.user?.profile.name ?? auth.user?.profile.preferred_username ?? auth.user?.profile.email ?? "Signed in",
  );
  const initials = displayName.trim().slice(0, 1).toUpperCase();

  async function signOut() {
    await queryClient.cancelQueries();
    queryClient.clear();
    await auth.signoutRedirect();
  }

  return (
    <Box className="app-shell">
      <AppBar position="sticky" elevation={0}>
        <Toolbar className="topbar" disableGutters>
          <Container maxWidth="lg" className="topbar-inner">
            <Stack alignItems="center" direction="row" spacing={1.25}>
              <Avatar className="brand-mark brand-mark-small"><StorefrontRoundedIcon fontSize="small" /></Avatar>
              <Typography fontWeight={750} letterSpacing="-0.02em">Northstar Supply</Typography>
            </Stack>
            <Stack className="main-nav" direction="row" spacing={0.5}>
              {navigation.map((item) => (
                <Button
                  aria-current={location.pathname === item.path ? "page" : undefined}
                  className={location.pathname === item.path ? "nav-link nav-link-active" : "nav-link"}
                  component={NavLink}
                  key={item.path}
                  startIcon={item.icon}
                  to={item.path}
                >
                  {item.label}
                </Button>
              ))}
            </Stack>
            <Stack alignItems="center" direction="row" spacing={1}>
              <Avatar className="account-avatar">{initials}</Avatar>
              <Typography className="account-name" noWrap variant="body2">{displayName}</Typography>
              <Tooltip title="Sign out">
                <IconButton aria-label="Sign out" color="inherit" onClick={() => void signOut()}>
                  <LogoutRoundedIcon fontSize="small" />
                </IconButton>
              </Tooltip>
            </Stack>
          </Container>
        </Toolbar>
      </AppBar>
      <Container component="main" maxWidth="lg" sx={{ py: { xs: 3, sm: 5 } }}>
        <Suspense fallback={<LoadingScreen />}>
          <Routes>
            <Route path="/" element={<Navigate replace to="/catalog" />} />
            <Route path="/catalog" element={<CatalogPage />} />
            <Route path="/customers" element={<CustomersPage />} />
            <Route path="/checkout" element={<CheckoutPage />} />
            <Route path="*" element={<Navigate replace to="/catalog" />} />
          </Routes>
        </Suspense>
      </Container>
    </Box>
  );
}

function LoadingScreen() {
  return (
    <Box alignItems="center" display="flex" justifyContent="center" minHeight="100vh">
      <Stack alignItems="center" spacing={2}>
        <CircularProgress aria-label="Loading storefront" />
        <Typography color="text.secondary">Preparing your storefront…</Typography>
      </Stack>
    </Box>
  );
}