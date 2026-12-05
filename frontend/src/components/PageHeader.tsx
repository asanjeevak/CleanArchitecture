import { Chip, Stack, Typography } from "@mui/material";

interface PageHeaderProps {
  eyebrow: string;
  title: string;
  description: string;
}

export function PageHeader({ eyebrow, title, description }: PageHeaderProps) {
  return (
    <Stack spacing={1} sx={{ mb: 3 }}>
      <Chip color="primary" label={eyebrow} size="small" sx={{ alignSelf: "flex-start", fontWeight: 700 }} />
      <Typography component="h1" variant="h3" sx={{ fontWeight: 750, letterSpacing: "-0.04em" }}>
        {title}
      </Typography>
      <Typography color="text.secondary" maxWidth={680}>
        {description}
      </Typography>
    </Stack>
  );
}