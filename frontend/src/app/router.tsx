import { createBrowserRouter } from "react-router";
import { AppBrandingPage } from "@/pages/app-branding";
import { AppInvitationsPage } from "@/pages/app-invitations";
import { AppJournalPage } from "@/pages/app-journal";
import { AppRolesPage } from "@/pages/app-roles";
import { AppUserPage } from "@/pages/app-user";
import { AppUsersPage } from "@/pages/app-users";
import { BrandingPage } from "@/pages/branding";
import { ConsentSettingsPage } from "@/pages/consent-settings";
import { JournalPage } from "@/pages/journal";
import { NotFoundPage } from "@/pages/not-found";
import { OverviewPage } from "@/pages/overview";
import { RetentionPage } from "@/pages/retention";
import { ExternalLoginPage } from "@/pages/external-login";
import { ProjectAppsPage } from "@/pages/project-apps";
import { ServicesPage } from "@/pages/services";
import { SignInSettingsPage } from "@/pages/sign-in-settings";
import { SubscriptionsPage } from "@/pages/subscriptions";
import { UserPage } from "@/pages/user";
import { UsersPage } from "@/pages/users";
import { ADMIN_BASE } from "@/shared/config/routes";
import { AppSection, AppSectionIndex } from "@/widgets/app-section";
import { SessionGate } from "./session-gate";

export const router = createBrowserRouter(
  [
    {
      element: <SessionGate />,
      children: [
        { index: true, element: <OverviewPage /> },
        { path: "users", element: <UsersPage /> },
        { path: "users/:userId", element: <UserPage /> },
        { path: "journal", element: <JournalPage /> },
        { path: "services", element: <ServicesPage /> },
        { path: "subscriptions", element: <SubscriptionsPage /> },
        { path: "apps", element: <ProjectAppsPage /> },
        { path: "external-login", element: <ExternalLoginPage /> },
        { path: "branding", element: <BrandingPage /> },
        { path: "sign-in", element: <SignInSettingsPage /> },
        { path: "consent", element: <ConsentSettingsPage /> },
        { path: "retention", element: <RetentionPage /> },
        {
          path: "apps/:clientId",
          element: <AppSection />,
          children: [
            { index: true, element: <AppSectionIndex /> },
            { path: "users", element: <AppUsersPage /> },
            { path: "users/:userId", element: <AppUserPage /> },
            { path: "roles", element: <AppRolesPage /> },
            { path: "invitations", element: <AppInvitationsPage /> },
            { path: "journal", element: <AppJournalPage /> },
            { path: "branding", element: <AppBrandingPage /> },
          ],
        },
        { path: "*", element: <NotFoundPage /> },
      ],
    },
  ],
  { basename: ADMIN_BASE },
);
